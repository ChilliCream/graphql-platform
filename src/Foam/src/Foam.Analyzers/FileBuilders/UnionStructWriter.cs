using System.Globalization;
using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.FileBuilders;

internal sealed class UnionStructWriter(CodeWriter writer)
{
    private const string MaybeNullWhenFalse = "[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] ";

    public void Write(
        string name,
        string visibility,
        IReadOnlyList<Case> cases,
        string? resultInterface = null,
        Action? writeResultMembers = null)
    {
        var tagType = cases.Count <= byte.MaxValue ? "byte" : "int";
        writer.Line("[global::System.Runtime.CompilerServices.Union]");
        writer.Open($"{visibility} readonly struct {name} : {name}.IUnionMembers{resultInterface}");
        writer.Line($"private readonly {tagType} _tag;");
        if (cases.Any(static item => item.IsReference))
        {
            writer.Line("private readonly object? _reference;");
        }
        for (var i = 0; i < cases.Count; i++)
        {
            if (!cases[i].IsReference)
            {
                writer.Line($"private readonly {cases[i].Type} _case{Tag(i)};");
            }
        }
        writer.Line();
        WriteConstructors(name, cases, tagType);
        var valueType = cases[0] is { IsSuccess: true, IsNullable: false } ? "object" : "object?";
        WriteMembers(cases, valueType);
        writeResultMembers?.Invoke();
        WriteProvider(name, cases, valueType);
        writer.Close();
    }

    private void WriteConstructors(string name, IReadOnlyList<Case> cases, string tagType)
    {
        if (cases.Any(static item => item.IsReference))
        {
            writer.Open($"private {name}(object? value, {tagType} tag)");
            writer.Line("_reference = value;");
            writer.Line(
                cases[0] is { IsSuccess: true, IsReference: true }
                    ? "_tag = tag == 1 || value is not null ? tag : default;"
                    : $"_tag = value is null ? ({tagType})0 : tag;");
            writer.Close();
        }
        for (var i = 0; i < cases.Count; i++)
        {
            if (!cases[i].IsReference)
            {
                var tag = Tag(i);
                writer.Open($"private {name}({cases[i].Type} value)");
                writer.Line($"_case{tag} = value;");
                writer.Line($"_tag = {tag};");
                writer.Close();
            }
        }
        writer.Line();
    }

    private void WriteMembers(IReadOnlyList<Case> cases, string valueType)
    {
        writer.Open($"{valueType} IUnionMembers.Value => _tag switch");
        for (var i = 0; i < cases.Count; i++)
        {
            var tag = Tag(i);
            var field = Field(cases, i);
            writer.Line($"{tag} => {field},");
        }
        // A user's union case may itself convert from null. Keep this switch typed as object.
        writer.Line(cases[0].IsSuccess ? "_ => (object?)null," : "_ => null,");
        writer.Close(";");
        var nullableSuccess = cases[0] is { IsSuccess: true, CanBeNull: true };
        var hasValue = nullableSuccess ? $" && (_tag != 1 || {Field(cases, 0)} is {{ }})" : "";
        writer.Line($"bool IUnionMembers.HasValue => _tag != 0{hasValue};");
        for (var i = 0; i < cases.Count; i++)
        {
            var item = cases[i];
            writer.Line();
            writer.Open($"bool IUnionMembers.TryGetValue({Parameter(item)})");
            WriteTryGetValue(cases, i);
            writer.Close();
        }
        writer.Line();
    }

    // An error case matches when Value would match it, so the type pattern and the other patterns agree.
    // One object can be a case's type while it sits under another case's tag or storage. The success case of a
    // step result is told apart by its tag alone: an object that is both the value and an error stays the value.
    private void WriteTryGetValue(IReadOnlyList<Case> cases, int index)
    {
        var item = cases[index];
        var tag = Tag(index);
        var hasSuccess = cases[0].IsSuccess;
        if (item.IsSuccess || !item.IsReference && !item.OverlapsOtherStorage)
        {
            var match = Matches(index);
            if (item is { IsSuccess: true, CanBeNull: true })
            {
                writer.Line($"var hasValue = {match} && {Field(cases, index)} is {{ }};");
                match = "hasValue";
            }
            writer.Line($"value = {match} ? {ReadCase(cases, index)} : default!;");
            writer.Line($"return {match};");
            return;
        }
        var notSuccess = hasSuccess ? "_tag != 1 && " : "";
        if (item.IsReference)
        {
            WriteMatch($"{notSuccess}_reference is {item.Type} reference", "reference");
            for (var i = 0; i < cases.Count; i++)
            {
                if (!cases[i].IsReference && cases[i].OverlapsOtherStorage)
                {
                    WriteMatch(
                        $"_tag == {Tag(i)} && (object?)_case{Tag(i)} is {item.Type} stored{Tag(i)}",
                        $"stored{Tag(i)}");
                }
            }
        }
        else
        {
            WriteMatch($"_tag == {tag}", $"_case{tag}");
            WriteMatch($"{notSuccess}_reference is {item.Type} boxed", "boxed");
        }
        writer.Line("value = default!;");
        writer.Line("return false;");

        void WriteMatch(string condition, string result)
        {
            writer.Open($"if ({condition})");
            writer.Line($"value = {result};");
            writer.Line("return true;");
            writer.Close();
        }
    }

    private void WriteProvider(string name, IReadOnlyList<Case> cases, string valueType)
    {
        writer.Open("public interface IUnionMembers");
        writer.Line($"{valueType} Value {{ get; }}");
        writer.Line("bool HasValue { get; }");
        foreach (var item in cases)
        {
            writer.Line($"bool TryGetValue({Parameter(item)});");
        }
        writer.Line();
        for (var i = 0; i < cases.Count; i++)
        {
            writer.Line($"static {name} Create({cases[i].Type} value) => new({CaseArguments(cases, i, "value")});");
        }
        writer.Close();
    }

    private static string Tag(int index) => (index + 1).ToString(CultureInfo.InvariantCulture);

    private static string Parameter(Case item)
        => $"{(item.IsReference ? MaybeNullWhenFalse : "")}out {item.Type} value";

    public static string Matches(int index) => $"_tag == {Tag(index)}";

    public static string ReadCase(IReadOnlyList<Case> cases, int index)
        => cases[index].IsReference ? $"({cases[index].Type})_reference!" : Field(cases, index);

    public static string CaseArguments(IReadOnlyList<Case> cases, int index, string value)
        => cases[index].IsReference ? $"{value}, {Tag(index)}" : value;

    private static string Field(IReadOnlyList<Case> cases, int index)
        => cases[index].IsReference ? "_reference" : $"_case{Tag(index)}";

    public readonly record struct Case(
        string Type,
        bool IsReference,
        bool OverlapsOtherStorage = false,
        bool IsSuccess = false,
        bool CanBeNull = false,
        bool IsNullable = false);
}
