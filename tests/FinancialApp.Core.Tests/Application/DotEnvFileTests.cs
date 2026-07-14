using FinancialApp.Core.Application;

namespace FinancialApp.Core.Tests.Application;

public sealed class DotEnvFileTests
{
    [Fact]
    public void Load_ParsesValuesAndIgnoresCommentsAndInvalidLines()
    {
        var path = Path.GetTempFileName();

        try
        {
            File.WriteAllLines(path,
            [
                "# local settings",
                "TITUSBOOKS_API_BASE_URL=\"http://192.0.2.10:5000\"",
                "TITUSBOOKS_API_ALLOW_INSECURE_REMOTE_HTTP=true",
                "invalid-line",
                string.Empty,
            ]);

            var values = DotEnvFile.Load(path);

            Assert.Equal("http://192.0.2.10:5000", values["TITUSBOOKS_API_BASE_URL"]);
            Assert.Equal("true", values["TITUSBOOKS_API_ALLOW_INSECURE_REMOTE_HTTP"]);
            Assert.Equal(2, values.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Load_ReturnsEmptyValuesWhenFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.env");

        var values = DotEnvFile.Load(path);

        Assert.Empty(values);
    }
}
