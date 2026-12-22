using Hypera.Persistence;

namespace Hypera.Runtime;

public sealed partial class CharacterStore
{
    /// <summary>
    /// Captures a complete, self-contained, immutable save state snapshot of all character schemas and
    /// per-character variable arrays without mutating live CoW epochs or sharing live backing arrays.
    /// </summary>
    internal CharacterStoreSaveStateSnapshot CaptureSaveStateSnapshot()
    {
        var intSchemas = new CharacterSlotSchema[_intSchemas.Count];
        for (int i = 0; i < _intSchemas.Count; i++)
        {
            intSchemas[i] = _intSchemas[i];
        }

        var strSchemas = new CharacterSlotSchema[_strSchemas.Count];
        for (int i = 0; i < _strSchemas.Count; i++)
        {
            strSchemas[i] = _strSchemas[i];
        }

        var characters = new CharacterRecordSaveState[_characters.Count];
        for (int c = 0; c < _characters.Count; c++)
        {
            CharacterRecord rec = _characters[c];

            int nonNullInts = 0;
            for (int i = 0; i < rec.IntSlots.Length; i++)
            {
                if (rec.IntSlots[i] is not null)
                {
                    nonNullInts++;
                }
            }

            var savedInts = nonNullInts > 0 ? new CharacterIntSlotSaveState[nonNullInts] : [];
            int wi = 0;
            for (int i = 0; i < rec.IntSlots.Length; i++)
            {
                long[]? arr = rec.IntSlots[i];
                if (arr is not null)
                {
                    savedInts[wi++] = new CharacterIntSlotSaveState(i, [.. arr]);
                }
            }

            int nonNullStrs = 0;
            for (int i = 0; i < rec.StrSlots.Length; i++)
            {
                if (rec.StrSlots[i] is not null)
                {
                    nonNullStrs++;
                }
            }

            var savedStrs = nonNullStrs > 0 ? new CharacterStrSlotSaveState[nonNullStrs] : [];
            int ws = 0;
            for (int i = 0; i < rec.StrSlots.Length; i++)
            {
                string?[]? arr = rec.StrSlots[i];
                if (arr is not null)
                {
                    savedStrs[ws++] = new CharacterStrSlotSaveState(i, [.. arr]);
                }
            }

            characters[c] = new CharacterRecordSaveState(rec.IsSp, savedInts, savedStrs);
        }

        return new CharacterStoreSaveStateSnapshot(intSchemas, strSchemas, characters);
    }

    /// <summary>
    /// Restores all character schemas and character records from <paramref name="snapshot"/> into fresh live arrays
    /// so <paramref name="snapshot"/> stays immutable and reusable across repeated restores, and any prior CoW undo
    /// snapshot records remain untouched.
    /// </summary>
    internal void RestoreSaveStateSnapshot(CharacterStoreSaveStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // 1. Match the saved arrays to live ones by name, kind and rank. The saved numbers are not used.
        int[] intPlaces = MatchSchemas(snapshot.IntSchemas, _intSchemas);
        int[] strPlaces = MatchSchemas(snapshot.StrSchemas, _strSchemas);

        // 2. Rebuild brand-new CharacterRecord instances stamped with the current _cowEpoch.
        _characters.Clear();
        int intCount = _intSchemas.Count;
        int strCount = _strSchemas.Count;

        for (int c = 0; c < snapshot.Characters.Length; c++)
        {
            CharacterRecordSaveState saved = snapshot.Characters[c];
            var intSlots = new long[]?[intCount];
            var intEpochs = new uint[intCount];
            for (int i = 0; i < saved.IntSlots.Length; i++)
            {
                CharacterIntSlotSaveState entry = saved.IntSlots[i];
                if ((uint)entry.DenseIndex < (uint)intPlaces.Length && intPlaces[entry.DenseIndex] is int place && place >= 0)
                {
                    intSlots[place] = [.. entry.Values];
                    intEpochs[place] = _cowEpoch;
                }
            }

            var strSlots = new string?[]?[strCount];
            var strEpochs = new uint[strCount];
            for (int i = 0; i < saved.StrSlots.Length; i++)
            {
                CharacterStrSlotSaveState entry = saved.StrSlots[i];
                if ((uint)entry.DenseIndex < (uint)strPlaces.Length && strPlaces[entry.DenseIndex] is int place && place >= 0)
                {
                    strSlots[place] = [.. entry.Values];
                    strEpochs[place] = _cowEpoch;
                }
            }

            _characters.Add(new CharacterRecord
            {
                IntSlots = intSlots,
                StrSlots = strSlots,
                IntSlotEpochs = intEpochs,
                StrSlotEpochs = strEpochs,
                IsSp = saved.IsSp,
                CowEpoch = _cowEpoch,
            });
        }
    }

    /// <summary>For each saved array, its place among the live ones, or -1. A saved size that a script set at run
    /// time is taken over.</summary>
    private int[] MatchSchemas(CharacterSlotSchema[] saved, List<CharacterSlotSchema> live)
    {
        var places = new int[saved.Length];
        for (int i = 0; i < saved.Length; i++)
        {
            CharacterSlotSchema old = saved[i];
            places[i] = -1;
            if (!_schemasByName.TryGetValue(old.Name, out CharacterSlotSchema? now)
                || now.ValueKind != old.ValueKind || now.SubRank != old.SubRank)
            {
                continue;
            }

            places[i] = now.DenseCharaVarIndex;
            if (now.Dim0 != old.Dim0 || now.Dim1 != old.Dim1 || now.Dim2 != old.Dim2)
            {
                CharacterSlotSchema resized = now with { Dim0 = old.Dim0, Dim1 = old.Dim1, Dim2 = old.Dim2 };
                live[now.DenseCharaVarIndex] = resized;
                _schemasByName[resized.Name] = resized;
                _slotLookup[resized.GlobalSlotId] = resized;
            }
        }

        return places;
    }

    /// <summary>
    /// Registers every live per-character array reference into <paramref name="liveArrayToTarget"/> so active
    /// <c>#DIM REF</c> / <c>#DIMS REF</c> frame bindings pointing into a character slot can be encoded as
    /// canonical <see cref="BoundRefTargetKind.CharacterSlot"/> handles.
    /// </summary>
    internal void RegisterLiveArraysForBoundRefLookup(Dictionary<object, BoundRefTargetSaveState> liveArrayToTarget)
    {
        for (int c = 0; c < _characters.Count; c++)
        {
            CharacterRecord rec = _characters[c];
            int intLim = Math.Min(rec.IntSlots.Length, _intSchemas.Count);
            for (int i = 0; i < intLim; i++)
            {
                long[]? arr = rec.IntSlots[i];
                if (arr is not null)
                {
                    liveArrayToTarget.TryAdd(
                        arr,
                        new BoundRefTargetSaveState(
                            BoundRefTargetKind.CharacterSlot,
                            SlotId: _intSchemas[i].GlobalSlotId,
                            SlotName: _intSchemas[i].Name,
                            CharacterIndex: c));
                }
            }

            int strLim = Math.Min(rec.StrSlots.Length, _strSchemas.Count);
            for (int i = 0; i < strLim; i++)
            {
                string?[]? arr = rec.StrSlots[i];
                if (arr is not null)
                {
                    liveArrayToTarget.TryAdd(
                        arr,
                        new BoundRefTargetSaveState(
                            BoundRefTargetKind.CharacterSlot,
                            SlotId: _strSchemas[i].GlobalSlotId,
                            SlotName: _strSchemas[i].Name,
                            CharacterIndex: c));
                }
            }
        }
    }
}
