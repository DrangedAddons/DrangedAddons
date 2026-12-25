using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace DrangedAddons;

/// <summary>Shows how the app is signed in to GitHub, signs in through the browser or with a pasted token, and signs out.</summary>
public partial class GitHubTokenWindow : Window
{
    // GitHub's "new fine-grained token" page, pre-filled with a name and description.
    const string NewTokenUrl = "https://github.com/settings/personal-access-tokens/new"
                               + "?name=DrangedAddons&description=Lets%20DrangedAddons%20check%20for%20addon%20updates";

    CancellationTokenSource? _signingIn;
    SignInCode? _code;

    /// <summary>True when a login was saved or removed, so the caller can recheck things.</summary>
    public bool Changed { get; private set; }

    public GitHubTokenWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        UpdateRemoveButton();
        if (!GitHubSignIn.Available)
        {
            SignInPanel.Visibility = Visibility.Collapsed;
            ShowTokenPanel();
        }
        Loaded += async (_, _) => await ShowStatusAsync();
        Closed += (_, _) => _signingIn?.Cancel();
    }

    void UpdateRemoveButton() =>
        RemoveButton.Visibility = TokenStore.Load() is null ? Visibility.Collapsed : Visibility.Visible;

    async Task ShowStatusAsync()
    {
        SourceText.Text = "Checking…";
        AllowanceText.Text = "";
        var access = await TryGetAccessAsync();
        // Asked for after the check, which can be what finds out the saved login no longer works.
        var problem = GitHubClient.SavedTokenProblem;
        ProblemText.Text = $"The login saved in DrangedAddons isn't being used: {problem}";
        ProblemText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        if (access is null)
        {
            SourceText.Text = "Couldn't reach GitHub";
            return;
        }
        SourceText.Text = access.SignedIn ? $"Signed in: {access.Source}" : "Not signed in";
        AllowanceText.Text = $"{access.Remaining:N0} of {access.Limit:N0} checks left this hour (resets at {access.Reset.ToLocalTime():t}).";
    }

    static async Task<GitHubAccess?> TryGetAccessAsync()
    {
        try
        {
            return await GitHubClient.GetAccessAsync();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Checks a login with GitHub and saves it. Shows what went wrong otherwise.</summary>
    async Task<bool> SaveLoginAsync(string token, string saved)
    {
        try
        {
            if (await GitHubClient.CheckTokenAsync(token) is not { } access)
            {
                ShowMessage("Couldn't reach GitHub to check it. Try again in a moment.", "DangerBrush");
                return false;
            }
            TokenStore.Save(token);
            GitHubClient.UseSavedToken(token);
            Changed = true;
            UpdateRemoveButton();
            ShowMessage($"{saved} You now have {access.Limit:N0} checks an hour.", "AccentBrush");
            await ShowStatusAsync();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            ShowMessage(ex.Message, "DangerBrush");
            return false;
        }
    }

    // ---- Sign in through the browser ----------------------------------------------------------------------------

    async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        MessageText.Visibility = Visibility.Collapsed;
        SignInButton.IsEnabled = false;
        var signingIn = _signingIn = new CancellationTokenSource();
        try
        {
            _code = await GitHubSignIn.StartAsync(signingIn.Token);
            CodeText.Text = _code.UserCode;
            SignInButton.Visibility = Visibility.Collapsed;
            CodePanel.Visibility = Visibility.Visible;
            var token = await GitHubSignIn.WaitAsync(_code, signingIn.Token);
            Activate(); // back from the browser
            await SaveLoginAsync(token, "Signed in.");
        }
        catch (OperationCanceledException) when (signingIn.IsCancellationRequested)
        {
            // Cancel, or the window closed.
        }
        catch (SignInException ex)
        {
            ShowMessage(ex.Message, "DangerBrush");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ShowMessage("Couldn't reach GitHub. Try again in a moment.", "DangerBrush");
        }
        finally
        {
            _code = null;
            CodePanel.Visibility = Visibility.Collapsed;
            SignInButton.Visibility = Visibility.Visible;
            SignInButton.IsEnabled = true;
        }
    }

    void OpenSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (_code is not { } code) return;
        try
        {
            Clipboard.SetText(code.UserCode);
        }
        catch (ExternalException)
        {
            // Another program has the clipboard: the code is on screen to type.
        }
        Process.Start(new ProcessStartInfo(code.Page) { UseShellExecute = true });
    }

    void CancelSignIn_Click(object sender, RoutedEventArgs e) => _signingIn?.Cancel();

    // ---- Use a token --------------------------------------------------------------------------------------------

    void UseToken_Click(object sender, RoutedEventArgs e) => ShowTokenPanel();

    void ShowTokenPanel()
    {
        UseTokenButton.Visibility = Visibility.Collapsed;
        TokenPanel.Visibility = Visibility.Visible;
    }

    void OpenGitHub_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(NewTokenUrl) { UseShellExecute = true });

    void TokenBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = TokenBox.Password.Trim().Length > 0;
        if (SaveButton.IsEnabled) MessageText.Visibility = Visibility.Collapsed;
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        ShowMessage("Checking the token with GitHub…", "MutedBrush");
        if (await SaveLoginAsync(TokenBox.Password.Trim(), "Saved.")) TokenBox.Clear();
        SaveButton.IsEnabled = TokenBox.Password.Trim().Length > 0;
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        TokenStore.Remove();
        GitHubClient.UseSavedToken(null);
        Changed = true;
        UpdateRemoveButton();
        ShowMessage("Signed out: the saved login was removed.", "MutedBrush");
        await ShowStatusAsync();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void ShowMessage(string text, string brushKey)
    {
        MessageText.Text = text;
        MessageText.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
        MessageText.Visibility = Visibility.Visible;
    }
}
