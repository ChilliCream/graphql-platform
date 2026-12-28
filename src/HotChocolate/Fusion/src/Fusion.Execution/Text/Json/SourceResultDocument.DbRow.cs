using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace HotChocolate.Fusion.Text.Json;

public sealed partial class SourceResultDocument
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct DbRow
    {
        internal const int Size = 12;

        // Sign bit is currently unassigned
        private readonly int _location;

        // Sign bit is used for "HasComplexChildren" (StartArray)
        private readonly int _sizeOrLengthUnion;

        // Top nybble is JsonTokenType
        // remaining nybbles are the number of rows to skip to get to the next value
        // This isn't limiting on the number of rows, since Span.MaxLength / sizeof(DbRow) can't
        // exceed that range.
        private readonly int _numberOfRowsAndTypeUnion;

        internal DbRow(
            JsonTokenType jsonTokenType,
            int location,
            int sizeOrLength,
            int numberOfRows,
            bool hasComplexChildren)
        {
            Debug.Assert(jsonTokenType is > JsonTokenType.None and <= JsonTokenType.Null);
            Debug.Assert((byte)jsonTokenType < 1 << 4);
            Debug.Assert(location >= 0);
            Debug.Assert(sizeOrLength >= UnknownSize);
            Debug.Assert(numberOfRows is >= 1 and <= 0x0FFFFFFF);
            Debug.Assert(Unsafe.SizeOf<DbRow>() == Size);

            _location = location;
            _sizeOrLengthUnion = hasComplexChildren
                // Set sign bit
                ? sizeOrLength | int.MinValue
                // Clear sign bit
                : sizeOrLength & int.MaxValue;
            _numberOfRowsAndTypeUnion = ((int)jsonTokenType << 28) | numberOfRows;
        }

        /// <summary>
        /// Writes the row with these values to <paramref name="destination"/>.
        /// <paramref name="sizeOrLength"/> must not be negative.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Write(
            ref byte destination,
            JsonTokenType jsonTokenType,
            int location,
            int sizeOrLength,
            int numberOfRows,
            bool hasComplexChildren)
        {
            Debug.Assert(jsonTokenType is > JsonTokenType.None and <= JsonTokenType.Null);
            Debug.Assert(location >= 0);
            Debug.Assert(sizeOrLength >= 0);
            Debug.Assert(numberOfRows is >= 1 and <= 0x0FFFFFFF);

            Unsafe.WriteUnaligned(ref destination, location);
            Unsafe.WriteUnaligned(
                ref Unsafe.Add(ref destination, sizeof(int)),
                hasComplexChildren ? sizeOrLength | int.MinValue : sizeOrLength);
            Unsafe.WriteUnaligned(
                ref Unsafe.Add(ref destination, 2 * sizeof(int)),
                ((int)jsonTokenType << 28) | numberOfRows);
        }

        /// <summary>
        /// Index into the payload
        /// </summary>
        internal int Location => _location;

        /// <summary>
        /// length of text in JSON payload (or number of elements if it's a JSON array)
        /// </summary>
        internal int SizeOrLength => _sizeOrLengthUnion & int.MaxValue;

        internal bool IsUnknownSize => _sizeOrLengthUnion == UnknownSize;

        /// <summary>
        /// String/PropertyName: Unescaping is required.
        /// Array: At least one element is an object/array.
        /// Otherwise; false
        /// </summary>
        internal bool HasComplexChildren => _sizeOrLengthUnion < 0;

        /// <summary>
        /// The shape node that the object that this EndObject row ends is identified as, or
        /// <see cref="SourceResultShape.NoNode"/> when the object is not identified.
        /// </summary>
        internal int ShapeNode
            => _sizeOrLengthUnion < 0 ? _sizeOrLengthUnion & int.MaxValue : SourceResultShape.NoNode;

        internal int NumberOfRows =>
            _numberOfRowsAndTypeUnion
            & 0x0FFFFFFF; // Number of rows that the current JSON element occupies within the database

        internal JsonTokenType TokenType => (JsonTokenType)(unchecked((uint)_numberOfRowsAndTypeUnion) >> 28);

        internal const int UnknownSize = -1;

        internal bool IsSimpleValue => TokenType >= JsonTokenType.PropertyName;
    }
}
