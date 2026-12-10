using GameTrainer.Core.Diagnostics;
using GameTrainer.Gui;

namespace GameTrainer.Tests;

public class GuiOptionsTests
{
    [Fact]
    public void No_arguments_preserve_default_catalog_discovery()
    {
        Assert.Null(GuiOptions.ParseCatalogDirectory([]));
    }

    [Theory]
    [InlineData("--catalog")]
    [InlineData("--CATALOG")]
    [InlineData("--CaTaLoG")]
    public void Explicit_relative_catalog_resolves_without_creating_a_directory(string option)
    {
        var relativePath = Path.Combine($"gui-options-{Guid.NewGuid():N}", "data");
        var fullPath = Path.GetFullPath(relativePath);

        Assert.Equal(fullPath, GuiOptions.ParseCatalogDirectory([option, relativePath]));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fullPath)));
        Assert.False(Directory.Exists(fullPath));
    }

    [Theory]
    [InlineData(new[] { "--catalog" }, "--catalog")]
    [InlineData(new[] { "--catalog", "" }, "--catalog")]
    [InlineData(new[] { "--catalog", " \t" }, "--catalog")]
    [InlineData(new[] { "--unknown", "data" }, "--unknown")]
    [InlineData(new[] { "data" }, "data")]
    [InlineData(new[] { "--catalog", "--unknown" }, "--catalog")]
    [InlineData(new[] { "--catalog", "data", "--catalog", "other" }, "--catalog")]
    [InlineData(new[] { "--catalog", "data", "--CATALOG", "other" }, "--CATALOG")]
    [InlineData(new[] { "--catalog", "data", "--unknown" }, "--unknown")]
    [InlineData(new[] { "--catalog", "data", "extra" }, "extra")]
    public void Invalid_options_report_a_useful_coded_argument_diagnostic(string[] args, string option)
    {
        var error = Assert.Throws<ArgumentException>(() => GuiOptions.ParseCatalogDirectory(args));

        Assert.Equal(ErrorCodes.CliInvalidOption, ErrorDiagnostic.Code(error));
        var diagnostic = ErrorDiagnostic.Format(error);
        Assert.Contains($"[{ErrorCodes.CliInvalidOption}]", diagnostic);
        Assert.Contains($"option={option}", diagnostic);
        Assert.Contains("--catalog <directory>", diagnostic);
    }

    [Fact]
    public void Invalid_filesystem_path_preserves_the_operational_cause_and_path()
    {
        const string path = "invalid\0catalog";
        var original = Assert.Throws<ArgumentException>(() => Path.GetFullPath(path));

        var error = Assert.Throws<ArgumentException>(() => GuiOptions.ParseCatalogDirectory(["--catalog", path]));

        Assert.Equal(original.Message, error.Message);
        Assert.Equal(ErrorCodes.CatalogWriteFailed, ErrorDiagnostic.Code(error));
        Assert.True(ErrorDiagnostic.IsOperational(error));
        Assert.Contains($"path={path}", ErrorDiagnostic.Format(error));
        Assert.DoesNotContain(ErrorCodes.CliInvalidOption, ErrorDiagnostic.Format(error));
    }
}
