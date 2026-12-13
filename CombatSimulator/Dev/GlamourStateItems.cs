// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace CombatSimulator.Dev;

/// <summary>
/// Reads one equipment slot (item and its two dyes) out of a Glamourer state string, as returned by
/// GetStateBase64: base64 of a version byte followed by gzip-compressed JSON (or plain JSON), with
/// <c>Equipment.&lt;Slot&gt;.ItemId / Stain / Stain2</c>. Nothing else of the state is used.
/// </summary>
public static class GlamourStateItems
{
    public static bool TryRead(string? base64, string slotName, out ulong itemId, out byte stain1, out byte stain2)
    {
        itemId = 0; stain1 = 0; stain2 = 0;
        if (string.IsNullOrEmpty(base64)) return false;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length < 2) return false;
            using var document = bytes[0] == (byte)'{' ? JsonDocument.Parse(bytes) : JsonDocument.Parse(Inflate(bytes));
            if (!document.RootElement.TryGetProperty("Equipment", out var equipment) ||
                equipment.ValueKind != JsonValueKind.Object ||
                !equipment.TryGetProperty(slotName, out var slot) || slot.ValueKind != JsonValueKind.Object ||
                !slot.TryGetProperty("ItemId", out var item) || !item.TryGetUInt64(out itemId))
                return false;
            if (slot.TryGetProperty("Stain", out var first) && first.TryGetByte(out var a)) stain1 = a;
            if (slot.TryGetProperty("Stain2", out var second) && second.TryGetByte(out var b)) stain2 = b;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static byte[] Inflate(byte[] bytes)
    {
        using var compressed = new MemoryStream(bytes, 1, bytes.Length - 1);
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        gzip.CopyTo(result);
        return result.ToArray();
    }
}
