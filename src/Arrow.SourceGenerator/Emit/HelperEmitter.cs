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

        EmitWhen(
            Uses(ConversionStrategy.DateOnlyDays),
            """
            // DateOnly.DayNumber of 1970-01-01, the Date32 epoch.
            private const int UnixEpochDayNumber = 719162;
            """
        );
        EmitWhen(
            Uses(
                ConversionStrategy.DateTimeWallClockMicroseconds,
                ConversionStrategy.DateTimeOffsetUtcMicroseconds
            ),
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
            plan.Fields.Any(field => !field.IsNullable && !field.Member.Type.IsValueType),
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
    }
}
