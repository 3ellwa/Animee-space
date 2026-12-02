using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MySpace.Core.Account;
using MySpace.Core.Api;
using MySpace.Services;

namespace MySpace.Dialogs;

/// <summary>Sign in, or create an account, with the same rules as the websites.</summary>
public sealed partial class SignInDialog : ContentDialog
{
    private static readonly Regex UserNamePattern = new("^[a-z0-9_]{3,20}$");
    private bool _creating;

    public SignInDialog()
    {
        InitializeComponent();
        IsPrimaryButtonEnabled = false;
    }

    /// <summary>Shows the dialog over the main window. Returns true when signed in.</summary>
    public static async Task<bool> OpenAsync(bool createAccount = false)
    {
        if (App.MainWindow?.Content is not FrameworkElement root) return false;
        var dialog = new SignInDialog { XamlRoot = root.XamlRoot, RequestedTheme = ElementTheme.Dark };
        if (createAccount) dialog.SetMode(true);
        await dialog.ShowAsync();
        return AppServices.Get<AccountService>().IsSignedIn;
    }

    private void OnSwitchMode(object sender, RoutedEventArgs e) => SetMode(!_creating);

    private void SetMode(bool creating)
    {
        _creating = creating;
        Title = creating ? "Create an account" : "Sign in";
        PrimaryButtonText = creating ? "Create account" : "Sign in";
        ConfirmBox.Visibility = creating ? Visibility.Visible : Visibility.Collapsed;
        ModeSwitch.Content = creating ? "Already have an account? Sign in" : "New here? Create an account";
        PasswordBox.Header = creating ? "Password (at least 8 characters)" : "Password";
        UserNameBox.Header = creating ? "Username (3–20: letters, numbers, _)" : "Username";
        ErrorBar.IsOpen = false;
        Validate();
    }

    private void OnInputChanged(object sender, RoutedEventArgs e)
    {
        ErrorBar.IsOpen = false;
        Validate();
    }

    private string UserName => UserNameBox.Text.Trim().ToLowerInvariant();

    private void Validate()
    {
        var ok = UserName.Length > 0 && PasswordBox.Password.Length > 0;
        if (_creating) ok = UserNamePattern.IsMatch(UserName) && PasswordBox.Password.Length >= 8 && ConfirmBox.Password.Length > 0;
        IsPrimaryButtonEnabled = ok;
    }

    private async void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (_creating && PasswordBox.Password != ConfirmBox.Password)
            {
                ShowError("The passwords don't match.");
                args.Cancel = true;
                return;
            }
            SetBusy(true);
            var account = AppServices.Get<AccountService>();
            if (_creating) await account.RegisterAsync(UserName, PasswordBox.Password);
            else await account.SignInAsync(UserName, PasswordBox.Password);
            Log.Info(_creating ? "account created" : "signed in");
        }
        catch (ApiException error)
        {
            Log.Warn($"sign-in failed ({(int?)error.Status})");
            ShowError(error.Message);
            args.Cancel = true;
        }
        catch (Exception error)
        {
            // Credential Manager refused the token, or similar: say so rather than pretend.
            Log.Error("sign-in failed", error);
            ShowError("Signing in worked, but the session could not be saved on this PC. " + error.Message);
            args.Cancel = true;
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    private void SetBusy(bool busy)
    {
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UserNameBox.IsEnabled = PasswordBox.IsEnabled = ConfirmBox.IsEnabled = ModeSwitch.IsEnabled = !busy;
        IsPrimaryButtonEnabled = !busy;
        if (!busy) Validate();
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
