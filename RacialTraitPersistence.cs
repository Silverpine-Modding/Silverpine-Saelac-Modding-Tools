#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Silverpine.ModdingTools;

/// <summary>
/// Only the statusEffects blob is extended. Vanilla effects retain their exact native list encoding;
/// custom effects use bounded, ID-keyed records after that list, never unresolved CLR names in it.
/// </summary>
internal static class RacialTraitPersistence
{
    private const string Marker = "ModdingTools.RacialTraits.1";
    internal const int MaximumPayload = 1024 * 1024;
    private const int MaximumRecords = 1024;
    private const int MaximumTotalPayload = 16 * 1024 * 1024;

    internal static void Write(List<StatusEffect> effects, BinaryWriter writer)
    {
        List<StatusEffect>? native = null;
        List<RacialTraitRecord>? records = null;
        long total = 0;
        for (int position = 0; position < effects.Count; position++)
        {
            StatusEffect effect = effects[position];
            if (!RacialTraits.TryGet(effect.GetType(), out var registration) && !(effect is UnavailableRacialTrait))
            {
                native?.Add(effect);
                continue;
            }
            // Avoid copying and validating every ordinary status list in a world save.
            native ??= effects.GetRange(0, position);
            records ??= new List<RacialTraitRecord>();
            if (records.Count >= MaximumRecords) throw new InvalidDataException("Too many racial-trait records.");
            if (effect is UnavailableRacialTrait missing) records.Add(new RacialTraitRecord
                { Owner = missing.Record.Owner, RacialId = missing.Record.RacialId, Payload = missing.Record.Payload, Position = position });
            else
            {
                using var memory = new MemoryStream();
                using var payload = new BinaryWriter(memory);
                // Do not swallow capture failures and silently remove a trait from a save.
                effect.Serialize(payload);
                payload.Flush();
                if (memory.Length > MaximumPayload || total + memory.Length > MaximumTotalPayload)
                    throw new InvalidDataException("Invalid racial-trait payload length.");
                records.Add(new RacialTraitRecord { Owner = registration.OwnerId, RacialId = registration.RacialId, Payload = memory.ToArray(), Position = position });
            }
            total += records[records.Count - 1].Payload.Length;
        }
        if (records == null || native == null) { TypeSerializationUtility.SerializeListWithType(effects, writer); return; }
        Validate(records, native.Count);
        TypeSerializationUtility.SerializeListWithType(native, writer);
        writer.Write(Marker);
        writer.Write(records.Count);
        foreach (var record in records)
        {
            writer.Write(record.Owner);
            writer.Write(record.RacialId);
            writer.Write(record.Position);
            writer.Write(record.Payload.Length);
            writer.Write(record.Payload);
        }
    }

    internal static List<StatusEffect> Read(BinaryReader reader)
    {
        var effects = TypeSerializationUtility.DeserializeListWithType<StatusEffect>(reader);
        if (reader.BaseStream.Position == reader.BaseStream.Length) return effects;
        if (reader.ReadString() != Marker) throw new InvalidDataException("Unknown racial-trait save extension.");
        int count = reader.ReadInt32();
        if (count < 0 || count > MaximumRecords) throw new InvalidDataException("Invalid racial-trait count.");
        var records = new List<RacialTraitRecord>();
        long total = 0;
        for (int i = 0; i < count; i++)
        {
            string owner = reader.ReadString();
            string id = reader.ReadString();
            int position = reader.ReadInt32();
            int size = reader.ReadInt32();
            if (size < 0 || size > MaximumPayload || (total += size) > MaximumTotalPayload ||
                size > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid racial-trait payload length.");
            records.Add(new RacialTraitRecord { Owner = owner, RacialId = id, Payload = reader.ReadBytes(size), Position = position });
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Unexpected data after racial-trait records.");
        Validate(records, effects.Count);
        int unapplied = 0;
        foreach (var record in records.OrderBy(x => x.Position))
        {
            if (RacialTraits.TryGet(record.RacialId, out var registration) &&
                (record.Owner == registration.OwnerId || (record.Owner.Length == 0 && record.Payload.Length == 0)))
            {
                try
                {
                    // No owner/payload means a preview of an unavailable trait was selected for a NEW
                    // character; it was never applied. Leave it absent so native reconciliation can
                    // apply it once now that its provider exists. This is not a saved effect restore.
                    if (record.Owner.Length == 0 && record.Payload.Length == 0) { unapplied++; continue; }
                    StatusEffect effect = registration.Create();
                    effect.remainingTurns = effect.maxTurns = -1;
                    using var payload = new BinaryReader(new MemoryStream(record.Payload, false));
                    effect.Deserialize(payload);
                    if (payload.BaseStream.Position != payload.BaseStream.Length)
                        throw new InvalidDataException("Trait did not consume its full saved payload.");
                    // Native load attaches target after this method. It does NOT call OnApply again.
                    effects.Insert(record.Position - unapplied, effect);
                    continue;
                }
                catch (Exception ex) { FrameworkDiagnostics.Report(registration.OwnerId, "restore racial trait " + registration.Id, ex); }
            }
            FrameworkDiagnostics.Record("Preserving inactive racial trait '" + record.RacialId + "'. Restore its provider before resaving.");
            effects.Insert(record.Position - unapplied, new UnavailableRacialTrait(record));
        }
        return effects;
    }

    private static void Validate(List<RacialTraitRecord> records, int nativeCount)
    {
        if (records.Count > MaximumRecords) throw new InvalidDataException("Too many racial-trait records.");
        long total = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var positions = new HashSet<int>();
        foreach (var record in records)
        {
            if (!RacialTraits.IsCustomId(record.RacialId) || record.RacialId.Length > RacialTraits.Prefix.Length + 200 ||
                record.Owner.Length > 200 || !ids.Add(record.RacialId) || record.Payload.Length > MaximumPayload ||
                record.Position < 0 || record.Position >= nativeCount + records.Count || !positions.Add(record.Position) ||
                (total += record.Payload.Length) > MaximumTotalPayload)
                throw new InvalidDataException("Invalid or duplicate racial-trait record.");
            try
            {
                string id = record.RacialId.Substring(RacialTraits.Prefix.Length);
                if (RacialTraits.ValidateId(id, "saved trait ID") != id ||
                    (record.Owner.Length != 0 && RacialTraits.ValidateId(record.Owner, "saved trait owner") != record.Owner))
                    throw new InvalidDataException("Noncanonical racial-trait identity.");
            }
            catch (ArgumentException ex) { throw new InvalidDataException("Invalid racial-trait identity.", ex); }
        }
    }
}
