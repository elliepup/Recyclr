using Recyclr.Services;

namespace Recyclr.Tests;

public class SetupErrorsTests
{
    [Theory]
    [InlineData("AADSTS700016: Application with identifier 'x' was not found in the directory 'y'.", "No app registration")]
    [InlineData("AADSTS50011: The redirect URI 'ms-appx-web://...' does not match.", "redirect URI")]
    [InlineData("AADSTS65001: The user or administrator has not consented to use the application.", "Grant admin consent")]
    [InlineData("AADSTS50194: Application 'x' is not configured as a multi-tenant application.", "single-tenant")]
    [InlineData("AADSTS90002: Tenant 'contoso.com' not found.", "tenant wasn't found")]
    public void Setup_problems_are_explained(string message, string expected)
    {
        Assert.Contains(expected, SetupErrors.Explain(new Exception(message)));
    }

    [Fact]
    public void The_code_is_found_in_an_inner_exception()
    {
        var ex = new InvalidOperationException("Sign-in failed.", new Exception("AADSTS700016: not found"));
        Assert.NotNull(SetupErrors.Explain(ex));
    }

    [Theory]
    [InlineData("The operation has timed out.")]
    [InlineData("AADSTS50126: Error validating credentials due to invalid username or password.")]
    public void Other_errors_are_left_alone(string message)
    {
        Assert.Null(SetupErrors.Explain(new Exception(message)));
    }
}
