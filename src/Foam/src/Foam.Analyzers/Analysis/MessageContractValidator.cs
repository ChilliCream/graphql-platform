using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks the contract visible to a caller entering a plan through a message.
/// </summary>
internal static class MessageContractValidator
{
    internal static DiagnosticInfo IncompatibleResponse(
        LocationInfo location,
        string step,
        string identity,
        (string Response, string Value, string Errors) observed,
        string messageInterface)
        => FoamDiagnosticBuilder
            .Create(Errors.IncompatibleMessageResponse, location)
            .Step(identity)
            .What(string.Format(MessageContractValidator_IncompatibleResponse_What, step, observed.Response))
            .Found(string.Format(MessageContractValidator_IncompatibleResponse_Found, observed.Value, observed.Errors))
            .FixWithMessage(
                messageInterface,
                string.Format(MessageContractValidator_IncompatibleResponse_Fix, messageInterface))
            .Avoid(MessageContractValidator_IncompatibleResponse_Avoid)
            .Build();

    public static void Validate(
        RecordInfo shape,
        StepContract contract,
        LocationInfo location,
        List<DiagnosticInfo> diagnostics,
        string? unknownErrorCall = null)
    {
        if (shape.Message is not { IsVisibleToAssembly: true })
        {
            return;
        }

        if (contract.Requires.Count != 0
            || contract.RequiresResult.Count != 0
            || contract.Inputs.Any(static input => input.Requires.Count != 0))
        {
            var inputs = contract.Inputs.Where(static input => input.Requires.Count != 0).ToArray();
            var facts = contract.Requires.Concat(inputs.SelectMany(static input => input.Requires)).ToArray();
            var results = contract.RequiresResult;
            var issue = FoamDiagnosticBuilder
                .Create(Errors.MessageEntryPrecondition, location)
                .Step(contract.DisplayName)
                .Input(inputs.Length == 1 ? inputs[0].Name : "")
                .Fact(facts.Length + results.Count == 1 ? facts.FirstOrDefault() ?? results[0] : "");
            if (results.Count == 0)
            {
                var affected =
                    inputs.Length == 0 ? contract.Name : string.Join(", ", inputs.Select(static item => item.Name));
                issue
                    .What(
                        string.Format(
                            MessageContractValidator_Validate_What,
                            contract.Name,
                            string.Join(", ", facts.Select(static fact => fact.Replace("global::", "")))))
                    .Found(string.Format(MessageContractValidator_Validate_Found, affected))
                    .Guide(string.Format(MessageContractValidator_Validate_Guide, contract.Name))
                    .Avoid(MessageContractValidator_Validate_Avoid);
            }
            else if (facts.Length == 0)
            {
                issue
                    .What(string.Format(MessageContractValidator_Validate_WhatResult, contract.Name, Quote(results)))
                    .Found(MessageContractValidator_Validate_FoundResult)
                    .Guide(string.Format(MessageContractValidator_Validate_GuideResult, contract.Name));
            }
            else
            {
                issue
                    .What(
                        string.Format(
                            MessageContractValidator_Validate_WhatEntryAndResult,
                            contract.Name,
                            Quote(facts),
                            Quote(results)))
                    .Found(MessageContractValidator_Validate_FoundEntryAndResult)
                    .Guide(string.Format(MessageContractValidator_Validate_GuideEntryAndResult, contract.Name));
            }
            diagnostics.Add(issue.Build());
        }

        foreach (var resource in contract.Resources)
        {
            diagnostics.Add(
                ResourceAnalysis.MissingResource(
                    contract,
                    location,
                    contract,
                    resource,
                    new(
                        MessageContractValidator_Validate_DispatchRegion,
                        MessageContractValidator_Validate_NoActiveScope,
                        Work: null)));
        }

        if (!contract.CanProjectMessageResponse)
        {
            // A failed declaration or binding already explains its own unknown errors.
            if (contract.MessageErrorSource == MessageErrorSource.InvalidCallee
                || diagnostics.Any(static issue => issue.DescriptorId == Errors.ErrorSwitchWithoutCatchAll.Id)
                || contract.MessageErrorSource == MessageErrorSource.None
                    && !contract.HasOpenErrorContract
                    && diagnostics.Any(static issue =>
                        Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error
                    ))
            {
                return;
            }

            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.IncompatibleMessageResponse, location)
                .Step(contract.DisplayName)
                .What(
                    string.Format(
                        MessageContractValidator_Validate_WhatUnknownErrors,
                        contract.Name,
                        shape.Message.DeclaredResponse))
                .Found(MessageContractValidator_Validate_FoundUnknownErrors);
            if (unknownErrorCall is { } call)
            {
                diagnostic.Guide(string.Format(MessageContractValidator_Validate_GuideUnknownErrorCall, call));
            }
            else if (contract.MessageErrorSource.HasFlag(MessageErrorSource.ObjectArm))
            {
                diagnostic.Guide(MessageContractValidator_Validate_GuideObjectArm);
            }

            diagnostics.Add(diagnostic.Build());
        }
        else if (shape.Message is { HasResult: false } && contract.Errors.Count != 0)
        {
            diagnostics.Add(
                IncompatibleResponse(
                    location,
                    contract.Name,
                    contract.DisplayName,
                    (shape.Message.DeclaredResponse, contract.Value, string.Join(", ", contract.Errors)),
                    $"{(shape.Message.IsQuery ? "IQuery" : "ICommand")}<{contract.Name}.Result>"));
        }
    }

    private static string Quote(IEnumerable<string> facts)
        => string.Join(", ", facts.Select(static fact => $"'{fact.Replace("global::", "")}'"));
}
