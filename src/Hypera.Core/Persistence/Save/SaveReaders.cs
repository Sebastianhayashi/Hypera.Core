using System.Text;

namespace Hypera.Persistence;

/// <summary>
/// What the arrays of one save file may hold together. Runs of zeros take next to no bytes, so the
/// size of the file says nothing about the arrays it declares.
/// </summary>
internal sealed class SaveArrayBudget
{
    // As many as a save state takes in one collection. VariableSize.csv can ask for more than a #DIM can.
    private const long MaxArrayElements = 4_000_000;
    private const long MaxFileElements = 8 * MaxArrayElements;
    private long _claimed;

    public void Claim(long d0, long d1 = 1, long d2 = 1)
    {
        // Each dimension is limited first, so the product cannot overflow.
        bool fits = d0 is >= 0 and <= MaxArrayElements
            && d1 is >= 0 and <= MaxArrayElements
            && d2 is >= 0 and <= MaxArrayElements
            && d0 * d1 <= MaxArrayElements
            && d0 * d1 * d2 <= MaxArrayElements
            && (_claimed += d0 * d1 * d2) <= MaxFileElements;
        if (!fits)
        {
            throw new InvalidDataException($"Save data declares too large an array: {d0}x{d1}x{d2}.");
        }
    }
}

internal sealed class SaveBinaryReader(Stream input, Encoding encoding, bool leaveOpen) : BinaryReader(input, encoding, leaveOpen)
{
    public SaveArrayBudget Arrays { get; } = new();
}

internal sealed class SaveTextReader(string text) : StringReader(text)
{
    public SaveArrayBudget Arrays { get; } = new();
}
