namespace Voidstrap.Exceptions;

internal sealed class AccountException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    public static string Describe(Exception exception) =>
        exception switch
        {
            AccountException => exception.Message,
            IOException or UnauthorizedAccessException => Strings.Accounts_Status_LoginBlocked,
            _ => string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, exception.Message),
        };
}
