using System.Globalization;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Builds a single-argument diagnostic and its machine-readable details from the same parts.
/// </summary>
internal sealed class FoamDiagnosticBuilder
{
    private readonly DiagnosticDescriptor _descriptor;
    private readonly Location _location;
    private readonly List<LocationInfo> _related = [];
    private string? _what;
    private string? _found;
    private string? _fix;
    private string? _fixMessage;
    private bool _omitCandidateList;
    private string[] _candidates = [];
    private string? _avoid;
    private string _step = "";
    private string _input = "";
    private string _fact = "";
    private (string Reason, string Composition)? _rejection;

    private FoamDiagnosticBuilder(DiagnosticDescriptor descriptor, Location location)
    {
        _descriptor = descriptor;
        _location = location;
    }

    public static string MessageFormat(string id, string what, string? found, string? fix, string? avoid)
        => FoamMessage.Format(what, found, fix, avoid, DiagnosticDocs.MessageTail(id));

    /// <summary>
    /// Sets repair instructions when there is no replacement C# to offer.
    /// </summary>
    public FoamDiagnosticBuilder Guide(string message) => FixWithMessage("", message);

    /// <summary>
    /// Sets the rendered edit and uses the catalog sentence to introduce it.
    /// </summary>
    public FoamDiagnosticBuilder FixWithMessage(FixSuggestion suggestion, string format)
    {
        var code = suggestion.Render(CompositionStyleDetector.At(_location));
        return FixWithMessage(code, string.Format(CultureInfo.InvariantCulture, format, DiagnosticSource.Quote(code)));
    }

    /// <summary>
    /// Creates a Roslyn diagnostic at the original source location.
    /// </summary>
    public Diagnostic BuildDiagnostic()
    {
        var info = Build();
        return Diagnostic.Create(
            _descriptor,
            _location,
            info.AdditionalLocations.Select(static site => site.ToLocation()),
            info.Properties.ToRoslyn(info.DescriptorId),
            info.Arguments[0]);
    }

    public FoamDiagnosticBuilder What(string text)
    {
        _what = text;
        return this;
    }

    public FoamDiagnosticBuilder Found(string text)
    {
        _found = text;
        return this;
    }

    public FoamDiagnosticBuilder Fix(string code)
    {
        _fix = code;
        _fixMessage = null;
        return this;
    }

    public FoamDiagnosticBuilder Fix(FixSuggestion suggestion)
        => Fix(suggestion.Render(CompositionStyleDetector.At(_location)));

    /// <summary>
    /// Sets the code in <c>foam.fix</c> and uses the supplied text in place of the default fix sentence if it is not blank.
    /// </summary>
    public FoamDiagnosticBuilder FixWithMessage(string code, string message)
    {
        _fix = code;
        _fixMessage = string.IsNullOrWhiteSpace(message) ? null : message;
        return this;
    }

    /// <summary>
    /// Renders alternatives in the authored style and records a replacement only when there is one choice.
    /// </summary>
    public FoamDiagnosticBuilder FixChoicesWithMessage(
        IEnumerable<FixSuggestion> suggestions,
        CompositionStyle style,
        string messageFormat)
    {
        var choices = suggestions.Select(suggestion => suggestion.Render(style)).ToArray();
        if (choices.Length == 0)
        {
            return this;
        }

        var displayed = string.Join(" or ", choices.Select(static code => $"'{DiagnosticSource.Quote(code)}'"));
        return FixWithMessage(
            choices.Length == 1 ? choices[0] : "",
            string.Format(CultureInfo.InvariantCulture, messageFormat, displayed));
    }

    /// <summary>
    /// Renders the source edit and inserts it into the specified fix sentence.
    /// </summary>
    public FoamDiagnosticBuilder FixWithMessage(FixSuggestion suggestion, Func<string, string> message)
    {
        var code = suggestion.Render(CompositionStyleDetector.At(_location));
        return FixWithMessage(code, message(code));
    }

    public FoamDiagnosticBuilder Candidates(IEnumerable<string> items)
    {
        _candidates = items
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static item => item, StringComparer.Ordinal)
            .ToArray();
        _omitCandidateList = false;
        return this;
    }

    /// <summary>
    /// Sets <c>foam.candidates</c> without displaying a candidate list in the diagnostic message.
    /// </summary>
    public FoamDiagnosticBuilder CandidatesWithoutMessage(IEnumerable<string> items)
    {
        Candidates(items);
        _omitCandidateList = true;
        return this;
    }

    public FoamDiagnosticBuilder Avoid(string text)
    {
        _avoid = text;
        return this;
    }

    public FoamDiagnosticBuilder At(Location relatedLocation)
    {
        if (relatedLocation != Location.None)
        {
            _related.Add(LocationInfo.At(relatedLocation));
        }
        return this;
    }

    public FoamDiagnosticBuilder Step(string identity)
    {
        _step = identity;
        return this;
    }

    public FoamDiagnosticBuilder Input(string name)
    {
        _input = name;
        return this;
    }

    public FoamDiagnosticBuilder Fact(string identity)
    {
        _fact = identity;
        return this;
    }

    /// <summary>
    /// Preserves why a plan was rejected and which composition it belongs to.
    /// </summary>
    public FoamDiagnosticBuilder PlanRejection(string reason, string composition)
    {
        _rejection = (reason, composition);
        return this;
    }

    public DiagnosticInfo Build()
    {
#if DEBUG
        if (string.IsNullOrWhiteSpace(_what))
        {
            ThrowHelper.MissingDiagnosticWhat();
        }
#endif
        var message = FoamMessage.Format(
            _what ?? "",
            _found,
            _fixMessage
                ?? (
                    string.IsNullOrWhiteSpace(_fix)
                        ? null
                        : string.Format(FoamDiagnosticBuilder_Build_DefaultFix, DiagnosticSource.Quote(_fix!))),
            FormatCandidates(),
            _avoid,
            DiagnosticDocs.MessageTail(_descriptor.Id));
        return CreateInfo([message]);
    }

    /// <summary>
    /// Supplies source values to a descriptor that defines its own message parts. The last slot takes an optional fix sentence.
    /// </summary>
    public DiagnosticInfo BuildWithOptionalFixArgument(params string[] arguments)
    {
        var values = new string[arguments.Length + 1];
        for (var i = 0; i < arguments.Length; i++)
        {
            values[i] = DiagnosticSource.Quote(arguments[i]).Trim();
        }
        values[arguments.Length] = _fixMessage is { } message ? " " + FoamMessage.SingleLine(message) : "";
        return CreateInfo(values);
    }

    private DiagnosticInfo CreateInfo(string[] arguments)
    {
        List<KeyValuePair<string, string?>> properties =
        [
            new("foam.step", _step),
            new("foam.input", _input),
            new("foam.fact", _fact),
            new("foam.fix", _fix ?? ""),
            new("foam.candidates", string.Join(";", _candidates)),
            new("foam.docs", DiagnosticDocs.PagePath(_descriptor.Id))
        ];
        if (_rejection is { } rejection)
        {
            properties.Add(new("foam.planNodeRejection", rejection.Reason));
            properties.Add(new("foam.composition", rejection.Composition));
        }
        return new DiagnosticInfo(_descriptor.Id, LocationInfo.At(_location), new(arguments))
        {
            AdditionalLocations = new(_related),
            Properties = new(properties)
        };
    }

    private string? FormatCandidates()
    {
        const int limit = 5;
        if (_omitCandidateList || _candidates.Length == 0)
        {
            return null;
        }
        var displayed = string.Join(", ", _candidates.Take(limit).Select(static candidate => $"'{candidate}'"));
        var remaining = _candidates.Length - limit;
        return remaining > 0
            ? string.Format(
                FoamDiagnosticBuilder_FormatCandidates_More,
                displayed,
                remaining.ToString(CultureInfo.InvariantCulture))
            : string.Format(FoamDiagnosticBuilder_FormatCandidates_List, displayed);
    }

    public static FoamDiagnosticBuilder Create(DiagnosticDescriptor descriptor, Location location)
        => new(descriptor, location);

    public static FoamDiagnosticBuilder Create(DiagnosticDescriptor descriptor, LocationInfo location)
        => new(descriptor, location.ToLocation());
}
