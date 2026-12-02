using GameTrainer.Core.Diagnostics;
using TorchSharp;
using static TorchSharp.torch;

namespace GameTrainer.Brain;

internal static class FiniteValues
{
    public static void Require(Tensor values, string quantity)
    {
        using var finite = isfinite(values);
        using var allFinite = finite.all();
        if (!allFinite.item<bool>())
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Nonfinite {quantity}."),
                ErrorCodes.TrainNonfiniteValue, ("quantity", quantity));
    }

    public static void Require(float value, string quantity)
    {
        if (!float.IsFinite(value))
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Nonfinite {quantity}: {value}."),
                ErrorCodes.TrainNonfiniteValue, ("quantity", quantity), ("value", value));
    }

    public static void Require(float[] values, string quantity)
    {
        for (var index = 0; index < values.Length; index++)
        {
            if (!float.IsFinite(values[index]))
            {
                var exception = ErrorDiagnostic.Annotate(
                    new InvalidOperationException($"Nonfinite {quantity} at index {index}: {values[index]}."),
                    ErrorCodes.TrainNonfiniteValue,
                    ("quantity", quantity), ("index", index), ("value", values[index]));
                throw exception;
            }
        }
    }
}
