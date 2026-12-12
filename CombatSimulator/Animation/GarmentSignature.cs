// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.

using System;
using System.Text.RegularExpressions;

namespace CombatSimulator.Animation;

internal static class GarmentSignature
{
    // Penumbra assigns the binding its own collection and revision. Preserve slot,
    // hash, variant and full file path for every material.
    private static readonly Regex CollectionPrefix = new(
        @"(\|[0-9]+:\|)[0-9]+_[0-9]+_(?=[0-9a-fA-F]{8}_[0-9a-fA-F]{4}\|)",
        RegexOptions.CultureInvariant);

    private static string Normalize(string signature)
        => CollectionPrefix.Replace(signature.Replace('\\', '/'), "$1");

    public static bool Matches(string model, string expected, string? actual)
    {
        int split = expected.IndexOf('|');
        return split > 0 && actual != null && string.Equals(Normalize(actual),
            Normalize(model + expected[split..]), StringComparison.OrdinalIgnoreCase);
    }
}
