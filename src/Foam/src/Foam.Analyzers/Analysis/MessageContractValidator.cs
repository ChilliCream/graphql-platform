using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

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
            .What($"Message '{step}' cannot expose response '{observed.Response}'.")
            .Found($"Execute produces '{observed.Value}' and can fail with '{observed.Errors}'.")
            .FixWithMessage(messageInterface, $"Use the generated result as the response: '{messageInterface}'.")
            .Avoid("Do not discard declared failures to keep a response-free command.")
            .Build();

    public static void Validate(
        RecordInfo shape,
        StepContract contract,
        LocationInfo location,
        List<DiagnosticInfo> diagnostics,
        string? unknownErrorCall = null)
    {
        if (shape.Message is null)
        {
            return;
        }

        if (contract.Requires.Count != 0
            || contract.Inputs.Any(static input => input.Requires.Count != 0 || input.OpenRequires.Count != 0))
        {
            var inputs = contract
                .Inputs.Where(static input => input.Requires.Count != 0 || input.OpenRequires.Count != 0)
                .ToArray();
            var facts = contract
                .Requires.Concat(inputs.SelectMany(static input => input.Requires.Concat(input.OpenRequires)))
                .ToArray();
            var input = inputs.Length == 1 ? inputs[0].Name : "";
            var affected =
                inputs.Length == 0 ? contract.Name : string.Join(", ", inputs.Select(static item => item.Name));
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.MessageEntryPrecondition, location)
                    .Step(contract.DisplayName)
                    .Input(input)
                    .Fact(facts.Length == 1 ? facts[0] : "")
                    .What(
                        $"Message '{contract.Name}' requires '{string.Join(", ", facts.Select(static fact => fact.Replace("global::", "")))}' at entry.")
                    .Found($"Mocha dispatch does not supply that proof for '{affected}'.")
                    .Guide($"Put the precondition on an inner step. Establish it inside '{contract.Name}.Execute'.")
                    .Avoid("Do not remove the safety check from the inner work.")
                    .Build());
        }

        foreach (var resource in contract.Resources)
        {
            diagnostics.Add(
                ResourceAnalysis.MissingResource(
                    contract,
                    location,
                    contract,
                    resource,
                    new("Mocha dispatch", "none", Work: null)));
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
                .What($"Message '{contract.Name}' cannot expose response '{shape.Message.DeclaredResponse}'.")
                .Found("Foam cannot determine every error type that Execute can return.");
            if (unknownErrorCall is { } call)
            {
                diagnostic.Guide(
                    $"Handle every error of '{call}' with OrElse or MapError, or call a step with known errors.");
            }
            else if (contract.MessageErrorSource.HasFlag(MessageErrorSource.ObjectArm))
            {
                diagnostic.Guide("Return concrete error types from MapError arms.");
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
}
