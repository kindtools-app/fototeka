using Fototeka;
using Xunit;

namespace Fototeka.Tests;

public class ReportProblemTests
{
    [Fact]
    public void Issue_address_has_the_version_edition_and_system_and_points_to_the_public_repository()
    {
        var url = ReportProblem.IssueUrl("1.4.1", store: true, "Microsoft Windows 10.0.26100 X64");
        Assert.StartsWith("https://github.com/kindtools-app/fototeka/issues/new?body=", url);
        var body = Uri.UnescapeDataString(url[(url.IndexOf("body=", StringComparison.Ordinal) + 5)..]);
        Assert.Contains("Fototeka 1.4.1 (Microsoft Store)", body);
        Assert.Contains("Microsoft Windows 10.0.26100 X64", body);
        Assert.Contains("fototeka.log", body);
        Assert.Contains("(exe)", Uri.UnescapeDataString(ReportProblem.IssueUrl("1.4.1", store: false, "x")));
        Assert.True(url.Length < 8000); // browsers and GitHub accept it
    }
}
