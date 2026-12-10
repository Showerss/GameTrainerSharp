using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Tests;

public class DiagnosticTests
{
    [Fact]
    public void Annotating_and_propagating_preserves_the_cause_and_origin()
    {
        var cause = new IOException("disk unavailable");
        var original = new InvalidOperationException("cannot capture", cause);
        var thrown = Record.Exception((Action)(() =>
        {
            try
            {
                throw original;
            }
            catch (InvalidOperationException error)
            {
                ErrorDiagnostic.Annotate(error, "LIVE_CAPTURE_FAILED", ("path", "origin"));
                throw;
            }
        }));
        Assert.Same(original, thrown);
        var stack = original.StackTrace;
        ErrorDiagnostic.Annotate(original, "TRAIN_FAILED", ("path", "outer"), ("episode", 3));
        Assert.Equal("LIVE_CAPTURE_FAILED", ErrorDiagnostic.Code(original));
        Assert.Equal("origin", original.Data["GameTrainer.Context.path"]);
        Assert.Equal(3, original.Data["GameTrainer.Context.episode"]);
        Assert.Same(cause, original.InnerException);
        Assert.Equal(stack, original.StackTrace);
        var report = ErrorDiagnostic.Format(original);
        Assert.Contains("[LIVE_CAPTURE_FAILED]", report);
        Assert.Contains("episode=3", report);
        Assert.Contains("disk unavailable", report);
        Assert.Contains(stack!, report);
    }

    [Fact]
    public void Unannotated_errors_still_report_original_details()
    {
        var error = new InvalidOperationException("unclassified", new IOException("cause"));
        Assert.Null(ErrorDiagnostic.Code(error));
        Assert.Contains("unclassified", ErrorDiagnostic.Format(error));
        Assert.Contains("cause", ErrorDiagnostic.Format(error));
    }

    [Fact]
    public void Boundary_annotations_rethrow_the_same_exception()
    {
        var original = new IOException("disk failed");
        var error = Record.Exception(() => ErrorDiagnostic.Run(
            "CATALOG_WRITE_FAILED", () => throw original, ("path", "catalog.json")));
        Assert.Same(original, error);
        Assert.Equal("CATALOG_WRITE_FAILED", ErrorDiagnostic.Code(error!));
        Assert.Contains("path=catalog.json", ErrorDiagnostic.Format(error!));
    }
}
