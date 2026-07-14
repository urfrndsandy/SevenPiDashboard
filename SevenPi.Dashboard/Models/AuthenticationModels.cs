namespace SevenPi.Dashboard.Models;

public sealed record AuthenticatedUser(string EmployeeId, string EmailAddress, string DisplayName, string Role, string Shift, string Category);

public sealed record LoginResult(bool Succeeded, AuthenticatedUser? User, string Message)
{
    public static LoginResult Success(AuthenticatedUser user) => new(true, user, string.Empty);
    public static LoginResult Fail(string message) => new(false, null, message);
}