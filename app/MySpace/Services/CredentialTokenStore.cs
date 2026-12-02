using MySpace.Core.Account;
using Windows.Security.Credentials;

namespace MySpace.Services;

/// <summary>
/// Keeps the session token in Windows Credential Manager (encrypted for this Windows user), never in
/// the database or settings files. The password itself is never stored anywhere.
/// </summary>
public sealed class CredentialTokenStore : ISessionTokenStore
{
    private const string Resource = "my space (animee.space)";
    private const string UserName = "session";

    public string? Load()
    {
        try
        {
            var credential = new PasswordVault().Retrieve(Resource, UserName);
            credential.RetrievePassword();
            return string.IsNullOrEmpty(credential.Password) ? null : credential.Password;
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070490)) // ERROR_NOT_FOUND: never signed in
        {
            return null;
        }
        catch (Exception error)
        {
            Log.Warn("reading the saved session failed", error);
            return null;
        }
    }

    public void Save(string token)
    {
        var vault = new PasswordVault();
        Clear();
        vault.Add(new PasswordCredential(Resource, UserName, token));
    }

    public void Clear()
    {
        var vault = new PasswordVault();
        try
        {
            foreach (var credential in vault.FindAllByResource(Resource)) vault.Remove(credential);
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070490)) { /* nothing saved */ }
    }
}
