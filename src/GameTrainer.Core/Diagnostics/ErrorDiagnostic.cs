using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace GameTrainer.Core.Diagnostics;

/// <summary>
/// Libraries annotate and rethrow; application boundaries report. Annotation preserves the original
/// exception and first specific code. This helper does not log or recover from failed operations.
/// </summary>
public static class ErrorDiagnostic
{
    private const string CodeKey = "GameTrainer.ErrorCode";
    private const string ContextPrefix = "GameTrainer.Context.";

    /// <summary>Adds a code and scalar context without overwriting originating diagnostics.</summary>
    public static T Annotate<T>(T exception, string? code, params (string Key, object? Value)[] context)
        where T : Exception
    {
        if (code is not null && Code(exception) is null)
            exception.Data[CodeKey] = code;
        foreach (var (key, value) in context)
        {
            if (value is not null && !exception.Data.Contains(ContextPrefix + key))
                exception.Data[ContextPrefix + key] = value;
        }
        return exception;
    }

    /// <summary>Gets the stable originating code, or null for an unclassified exception.</summary>
    public static string? Code(Exception exception) => exception.Data[CodeKey] as string;

    /// <summary>Recognizes coded failures and expected local file, validation, and backend failures.</summary>
    public static bool IsOperational(Exception exception) =>
        Code(exception) is not null ||
        exception is IOException or UnauthorizedAccessException or JsonException
            or Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException;

    /// <summary>
    /// Exception filter that annotates operational failures and returns false so the exception
    /// propagates untouched: <c>catch (Exception e) when (ErrorDiagnostic.AnnotateOperational(e, ...))</c>.
    /// </summary>
    public static bool AnnotateOperational(Exception exception, string? code, params (string Key, object? Value)[] context)
    {
        if (IsOperational(exception))
            Annotate(exception, code, context);
        return false;
    }

    /// <summary>Recognizes a missing file or directory.</summary>
    public static bool IsMissingPath(Exception exception) =>
        exception is FileNotFoundException or DirectoryNotFoundException;

    /// <summary>Annotates an expected boundary failure and rethrows the same exception with its stack intact.</summary>
    public static T Run<T>(string code, Func<T> operation, params (string Key, object? Value)[] context)
    {
        try
        {
            return operation();
        }
        catch (Exception exception) when (IsOperational(exception))
        {
            Annotate(exception, code, context);
            throw;
        }
    }

    /// <summary>Annotates an expected boundary failure without converting it into success.</summary>
    public static void Run(string code, Action operation, params (string Key, object? Value)[] context)
    {
        try
        {
            operation();
        }
        catch (Exception exception) when (IsOperational(exception))
        {
            Annotate(exception, code, context);
            throw;
        }
    }

    /// <summary>Formats a readable code and context, optionally followed by original exception details.</summary>
    public static string Format(Exception exception, bool includeDetails = true)
    {
        var code = Code(exception);
        var context = exception.Data.Cast<DictionaryEntry>()
            .Where(entry => entry.Key is string key && key.StartsWith(ContextPrefix, StringComparison.Ordinal))
            .Select(entry =>
                $"{((string)entry.Key)[ContextPrefix.Length..]}=" +
                $"{Convert.ToString(entry.Value, CultureInfo.InvariantCulture)}");
        var fields = string.Join(", ", context);
        var summary = $"{(code is null ? exception.GetType().Name : $"[{code}]")} {exception.Message}";
        if (fields.Length > 0)
            summary += $" ({fields})";
        return includeDetails ? $"{summary}{Environment.NewLine}{exception}" : summary;
    }
}
