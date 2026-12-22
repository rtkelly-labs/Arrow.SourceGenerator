using System.Linq;
using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// Emits the private constants and helpers the other emitters call, and only those a plan needs.
/// Helpers are implementation detail: always <c>private</c>, never part of the budgeted surface.
/// </summary>
internal static class HelperEmitter
{
    private const string Arrow = ArrowTypes.Arrow;
    private const string Types = ArrowTypes.Types;

    // Lets nullable flow analysis in the generated code see that a throw helper never returns.
    private const string DoesNotReturn = "[global::System.Diagnostics.CodeAnalysis.DoesNotReturn]";

    public static void Emit(SourceWriter writer, EmissionPlan plan)
    {
        string modelName = SourceNames.StringLiteral(plan.Target.Name);

        bool Uses(params ConversionStrategy[] conversions) =>
            plan.Fields.Any(field => conversions.Contains(field.Leaf.Conversion));

        void EmitWhen(bool needed, string helper)
        {
            if (needed)
            {
                writer.Line();
                writer.Lines(helper);
            }
        }

        bool storesTimestamps = Uses(
            ConversionStrategy.DateTimeWallClockMicroseconds,
            ConversionStrategy.DateTimeOffsetUtcMicroseconds
        );

        EmitWhen(
            Uses(ConversionStrategy.DateOnlyDays),
            """
            // DateOnly.DayNumber of 1970-01-01, the Date32 epoch.
            private const int UnixEpochDayNumber = 719162;
            """
        );
        EmitWhen(
            storesTimestamps,
            """
            // Microseconds from 0001-01-01 (DateTime tick zero) to 1970-01-01.
            private const long UnixEpochMicroseconds = 62135596800000000L;
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.GuidBigEndian),
            $$"""
            private static readonly byte[] GuidZeroBytes = new byte[16];

            // Big-endian order throughout, as in RFC 4122, uuid.bytes and the arrow.uuid extension.
            private static void AppendGuidBigEndian({{Arrow}}.ArrowBuffer.Builder<byte> values, global::System.Guid value)
            {
                global::System.Span<byte> bytes = stackalloc byte[16];
                value.TryWriteBytes(bytes, bigEndian: true, out _);
                values.Append((global::System.ReadOnlySpan<byte>)bytes);
            }
            """
        );
        EmitWhen(
            true,
            $$"""
            {{DoesNotReturn}}
            private static void ThrowCollectionChanged()
            {
                throw new global::System.InvalidOperationException("The row collection changed while it was being converted: it no longer yields Count rows.");
            }
            """
        );
        EmitWhen(
            !plan.Target.IsValueType,
            $$"""
            {{DoesNotReturn}}
            private static void ThrowNullRow(int index)
            {
                throw new global::System.ArgumentException("Row " + index + " is null; " + {{modelName}} + " rows must not be null.", "rows");
            }
            """
        );
        EmitWhen(
            plan.Fields.Any(field =>
                !field.IsNullable && !(field.Member.Type.IsValueType && field.Storage.IsValueType)
            ),
            $$"""
            {{DoesNotReturn}}
            private static void ThrowRequiredNull(int index, string field)
            {
                throw new global::System.ArgumentException("Row " + index + ": the value for non-nullable Arrow field '" + field + "' is null.", "rows");
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.Decimal128),
            $$"""
            {{DoesNotReturn}}
            private static void ThrowDoesNotFit(int index, string field, string arrowType, global::System.Exception inner)
            {
                throw new global::System.ArgumentException("Row " + index + ": the value for Arrow field '" + field + "' does not fit " + arrowType + "; nothing is rounded or truncated.", "rows", inner);
            }
            """
        );
        EmitWhen(
            true,
            $$"""
            private static int FindField({{Arrow}}.RecordBatch batch, string name, ref global::System.Collections.Generic.List<string>? errors)
            {
                int found = -1;
                int matches = 0;
                var fields = batch.Schema.FieldsList;
                for (int i = 0; i < fields.Count; i++)
                {
                    if (string.Equals(fields[i].Name, name, global::System.StringComparison.Ordinal))
                    {
                        found = i;
                        matches++;
                    }
                }
                if (matches == 1) return found;
                AddError(ref errors, name, matches == 0 ? "is missing" : "appears " + matches + " times, so it is ambiguous");
                return -1;
            }

            private static void AddError(ref global::System.Collections.Generic.List<string>? errors, string field, string problem)
            {
                (errors ??= new global::System.Collections.Generic.List<string>()).Add("field '" + field + "' " + problem);
            }

            private static string? CheckColumnShape({{Arrow}}.RecordBatch batch, int index, {{Arrow}}.IArrowArray column, {{Types}}.ArrowTypeId expected, string expectedName)
            {
                {{Types}}.IArrowType type = column.Data.DataType;
                if (type.TypeId == {{Types}}.ArrowTypeId.Dictionary) return "is dictionary-encoded, which is not supported; decode it first";
                if (type.TypeId == {{Types}}.ArrowTypeId.Extension) return "has an extension type, which is not supported; expected " + expectedName;
                if (type.TypeId != expected) return "expected " + expectedName + ", found " + type.Name;
                if (batch.Schema.FieldsList[index].DataType.TypeId != type.TypeId) return "is declared as " + batch.Schema.FieldsList[index].DataType.Name + " by the schema but its column holds " + type.Name;
                if (column.Length != batch.Length) return "has " + column.Length + " values but the batch has " + batch.Length + " rows";
                return null;
            }
            """
        );
        EmitWhen(
            Uses(
                ConversionStrategy.Decimal128,
                ConversionStrategy.TimeOnlyMicroseconds,
                ConversionStrategy.DateTimeWallClockMicroseconds,
                ConversionStrategy.DateTimeOffsetUtcMicroseconds,
                ConversionStrategy.TimeSpanMicroseconds,
                ConversionStrategy.GuidBigEndian
            ),
            $$"""
            // The same type id is not the same type: the schema field must carry the parameters the
            // values are decoded with, not only the array (a schema that claims Decimal128(18, 2) over
            // (18, 4) data misdescribes every value).
            private static string? CheckTypeParameters({{Arrow}}.RecordBatch batch, int index, {{Arrow}}.IArrowArray column, global::System.Func<{{Types}}.IArrowType, string?> mismatch)
            {
                if (mismatch(column.Data.DataType) is string actual) return actual;
                return mismatch(batch.Schema.FieldsList[index].DataType) is string declared ? "has a schema field whose type disagrees with its column: " + declared : null;
            }
            """
        );
        // NullCount is only a claim: the reader decides null-ness from the bitmap, and a
        // non-nullable field is checked with NullCount, so the two must agree. A negative
        // NullCount means "not computed", which Apache.Arrow derives from the bitmap itself.
        EmitWhen(
            true,
            $$"""
            private static string? CheckValidity({{Arrow}}.ArrayData data)
            {
                long bits = (long)data.Offset + data.Length;
                if (data.Offset < 0 || data.Length < 0) return "has a negative offset or length";
                if (data.Buffers.Length == 0) return "has no buffers";
                {{Arrow}}.ArrowBuffer validity = data.Buffers[0];
                if (data.NullCount > 0 && validity.IsEmpty) return "declares nulls but has no validity bitmap";
                if (!validity.IsEmpty && validity.Length < (bits + 7) / 8) return "has a validity bitmap shorter than its length";
                if (!validity.IsEmpty && data.NullCount >= 0)
                {
                    global::System.ReadOnlySpan<byte> map = validity.Span;
                    long unset = 0;
                    for (long i = data.Offset; i < bits; i++)
                    {
                        if ((map[(int)(i >> 3)] & (1 << (int)(i & 7))) == 0) unset++;
                    }
                    if (unset != data.NullCount) return "declares " + data.NullCount + " null value(s) but its validity bitmap marks " + unset;
                }
                return null;
            }

            // byteWidth 0 means bit-packed (Boolean).
            private static string? CheckFixedWidth({{Arrow}}.IArrowArray column, int byteWidth)
            {
                {{Arrow}}.ArrayData data = column.Data;
                string? problem = CheckValidity(data);
                if (problem is not null) return problem;
                if (data.Buffers.Length < 2) return "is missing its value buffer";
                long end = (long)data.Offset + data.Length;
                long needed = byteWidth == 0 ? (end + 7) / 8 : end * byteWidth;
                return data.Buffers[1].Length < needed ? "has a value buffer of " + data.Buffers[1].Length + " bytes where " + needed + " are required" : null;
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.Utf8, ConversionStrategy.Binary),
            $$"""
            private static string? CheckOffsets({{Arrow}}.BinaryArray array)
            {
                {{Arrow}}.ArrayData data = array.Data;
                string? problem = CheckValidity(data);
                if (problem is not null) return problem;
                if (data.Buffers.Length < 3) return "is missing its offset or value buffer";
                // The Arrow format lets an array with no rows omit its offsets.
                if (data.Length == 0 && data.Buffers[1].IsEmpty) return null;
                long slots = (long)data.Offset + data.Length + 1;
                if (data.Buffers[1].Length < slots * 4) return "has an offset buffer shorter than its length";
                global::System.ReadOnlySpan<int> offsets = array.ValueOffsets;
                int valuesLength = array.ValueBuffer.Length;
                int previous = offsets[0];
                if (previous < 0 || previous > valuesLength) return "has an offset outside its value buffer at slot 0";
                for (int k = 1; k < offsets.Length; k++)
                {
                    int offset = offsets[k];
                    if (offset < previous || offset > valuesLength) return "has offsets that decrease or run past its value buffer at slot " + (k - 1);
                    previous = offset;
                }
                return null;
            }
            """
        );
        EmitWhen(
            true,
            """
            private static global::System.IO.InvalidDataException OutOfRange(int row, string field, string clrType)
            {
                return new global::System.IO.InvalidDataException("Row " + row + ": the value in Arrow field '" + field + "' is outside the range of " + clrType + ".");
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.Decimal128),
            $$"""
            // Exact by construction. Apache.Arrow's Decimal128Array.GetValue rounds a value with more
            // significant digits than System.Decimal holds; this reads the 128-bit unscaled integer and
            // accepts it only when it is exactly representable in System.Decimal, so nothing is ever rounded.
            private static decimal ReadDecimal({{Arrow}}.Decimal128Array array, int row, string field, byte scale)
            {
                global::System.Int128 unscaled = global::System.Buffers.Binary.BinaryPrimitives.ReadInt128LittleEndian(array.GetBytes(row));
                bool negative = unscaled < 0;
                if (unscaled == global::System.Int128.MinValue) throw OutOfRange(row, field, "System.Decimal");
                global::System.UInt128 magnitude = (global::System.UInt128)(negative ? -unscaled : unscaled);
                // A wide unscaled integer can still be exact: trailing decimal zeros are stripped (reducing
                // the scale) until it fits, so 10^19 at scale 18 reads as 10000000000000000000m.
                while ((magnitude >> 96) != 0)
                {
                    if (scale == 0 || magnitude % 10 != 0) throw OutOfRange(row, field, "System.Decimal");
                    magnitude /= 10;
                    scale--;
                }
                return new decimal((int)(uint)magnitude, (int)(uint)(magnitude >> 32), (int)(uint)(magnitude >> 64), negative, scale);
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.DateOnlyDays),
            """
            private static global::System.DateOnly ToDateOnly(int days, int row, string field)
            {
                long dayNumber = (long)days + UnixEpochDayNumber;
                if (dayNumber < 0 || dayNumber > global::System.DateOnly.MaxValue.DayNumber) throw OutOfRange(row, field, "System.DateOnly");
                return global::System.DateOnly.FromDayNumber((int)dayNumber);
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.TimeOnlyMicroseconds),
            """
            private static global::System.TimeOnly ToTimeOnly(long microseconds, int row, string field)
            {
                if (microseconds < 0 || microseconds >= 86400000000L) throw OutOfRange(row, field, "System.TimeOnly");
                return new global::System.TimeOnly(microseconds * 10L);
            }
            """
        );
        EmitWhen(
            storesTimestamps,
            """
            private static long ToTicks(long microseconds, int row, string field, string clrType)
            {
                if (microseconds < -UnixEpochMicroseconds || microseconds > global::System.DateTime.MaxValue.Ticks / 10L - UnixEpochMicroseconds) throw OutOfRange(row, field, clrType);
                return (microseconds + UnixEpochMicroseconds) * 10L;
            }
            """
        );
        EmitWhen(
            Uses(ConversionStrategy.TimeSpanMicroseconds),
            """
            private static global::System.TimeSpan ToTimeSpan(long microseconds, int row, string field)
            {
                if (microseconds > global::System.TimeSpan.MaxValue.Ticks / 10L || microseconds < global::System.TimeSpan.MinValue.Ticks / 10L) throw OutOfRange(row, field, "System.TimeSpan");
                return new global::System.TimeSpan(microseconds * 10L);
            }
            """
        );
    }
}
