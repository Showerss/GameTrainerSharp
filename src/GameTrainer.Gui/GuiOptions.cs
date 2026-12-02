using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Gui;

/// <summary>Explicit catalog selection for GUI launchers; no arguments retain default discovery.</summary>
public static class GuiOptions
{
    /// <summary>Resolves --catalog &lt;directory&gt; without creating or opening the catalog.</summary>
    public static string? ParseCatalogDirectory(string[] args)
    {
        string? directory = null;
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (!string.Equals(option, "--catalog", StringComparison.OrdinalIgnoreCase))
                throw InvalidOption(option, "Unknown option.");
            if (directory is not null)
                throw InvalidOption(option, "Duplicate option.");
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw InvalidOption(option, "Missing directory.");

            directory = args[++index];
            if (string.IsNullOrWhiteSpace(directory))
                throw InvalidOption(option, "Directory must not be blank.");
        }

        return directory is null ? null : ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => Path.GetFullPath(directory), ("path", directory));
    }

    private static ArgumentException InvalidOption(string option, string reason) =>
        ErrorDiagnostic.Annotate(
            new ArgumentException($"{reason} Usage: --catalog <directory>"),
            ErrorCodes.CliInvalidOption, ("option", option));
}
