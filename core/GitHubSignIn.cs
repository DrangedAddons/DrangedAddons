using System.Text.Json;

namespace DrangedAddons;

/// <summary>What GitHub gives to start a sign-in: the code to type at <see cref="Page"/>, and how to ask whether it was.</summary>
public sealed record SignInCode(string UserCode, string Page, string DeviceCode, TimeSpan Interval, DateTimeOffset Expires);

/// <summary>GitHub refused or ended the sign-in; the message is for the user.</summary>
public sealed class SignInException(string message) : Exception(message);

/// <summary>
/// Signing in through the browser (GitHub's device flow): the app shows a short code, the user types it on github.com
/// and approves, and GitHub hands the app a token. No scopes are asked for, so it can only read public data.
/// </summary>
public static class GitHubSignIn
{
    // The DrangedAddons OAuth app on GitHub (organisation settings → OAuth apps), with device flow on. A client ID is
    // public by design; the device flow needs no secret, so there is none.
    const string AppClientId = "";

    static readonly bool IsDev = Environment.GetEnvironmentVariable("DRANGEDADDONS_DEV") == "1";
    static string? Dev(string name) => IsDev ? Environment.GetEnvironmentVariable(name) : null;
    static readonly string ClientId = Dev("DRANGEDADDONS_GITHUB_CLIENT") ?? AppClientId;
    static readonly string Site = Dev("DRANGEDADDONS_GITHUB_SITE") ?? "https://github.com";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Whether this build has an OAuth app to sign in with; without one only tokens can be used.</summary>
    public static bool Available => ClientId.Length > 0;

    public static async Task<SignInCode> StartAsync(CancellationToken ct = default)
    {
        using var doc = await PostAsync("/login/device/code", new() { ["client_id"] = ClientId }, ct);
        var root = doc.RootElement;
        if (Text(root, "user_code") is not { } user || Text(root, "device_code") is not { } device)
            throw new SignInException("GitHub couldn't start the sign-in: " + (Text(root, "error_description") ?? "unexpected answer") + ".");
        // Only ever send the user to GitHub itself.
        var page = Text(root, "verification_uri") is { } uri && uri.StartsWith(Site + "/", StringComparison.Ordinal)
            ? uri
            : Site + "/login/device";
        return new SignInCode(user, page, device, TimeSpan.FromSeconds(Math.Max(1, Number(root, "interval", 5))),
            DateTimeOffset.Now.AddSeconds(Number(root, "expires_in", 900)));
    }

    /// <summary>Waits until the code is approved and returns the token. Throws when it's refused or runs out.</summary>
    public static async Task<string> WaitAsync(SignInCode code, CancellationToken ct = default)
    {
        var interval = code.Interval;
        while (DateTimeOffset.Now < code.Expires)
        {
            await Task.Delay(interval, ct);
            JsonDocument doc;
            try
            {
                doc = await PostAsync("/login/oauth/access_token", new()
                {
                    ["client_id"] = ClientId,
                    ["device_code"] = code.DeviceCode,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                }, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
                continue; // a dropped connection: the code is still good, ask again
            }
            using (doc)
            {
                if (Text(doc.RootElement, "access_token") is { } token) return token;
                switch (Text(doc.RootElement, "error"))
                {
                    case "authorization_pending":
                        break;
                    case "slow_down":
                        interval = TimeSpan.FromSeconds(Math.Max(interval.TotalSeconds + 5, Number(doc.RootElement, "interval", 0)));
                        break;
                    case "access_denied":
                        throw new SignInException("The sign-in was cancelled on GitHub.");
                    case "expired_token":
                        throw new SignInException("That code ran out. Start again for a new one.");
                    default:
                        throw new SignInException("GitHub ended the sign-in: " + (Text(doc.RootElement, "error_description") ?? "unexpected answer") + ".");
                }
            }
        }
        throw new SignInException("That code ran out. Start again for a new one.");
    }

    static async Task<JsonDocument> PostAsync(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Site + path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await Http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonDocument.Parse(body); // errors come as JSON too, some with a 4xx status
        }
        catch (JsonException)
        {
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}.");
        }
    }

    static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static int Number(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : fallback;
}
