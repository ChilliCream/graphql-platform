using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// The declaration identities and generated factory classes that can affect a plan's calls.
/// </summary>
internal readonly record struct CallDependencies(
    EquatableArray<string> ShortNames,
    EquatableArray<StepIdentityInfo> Targets,
    EquatableArray<string> FactoryNamespaces)
{
    public static CallDependencies Collect(DeclarationInfo declaration, CancellationToken cancellationToken)
    {
        if (declaration.Body is not { } authored
            || authored.CallCount == 0 && declaration.PrivateConstructions.Count == 0)
        {
            return default;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<StepIdentityInfo>();
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        Visit(authored.Root, authored);
        foreach (var (_, construction) in declaration.PrivateConstructions)
        {
            Visit(construction.Body!.Root, construction.Body);
        }
        return new(new(names), new(targets), new(namespaces));

        void Visit(PlanOperationInfo node, PlanBodyInfo body)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is CallOperationInfo call)
            {
                if (call.PrivateComposition is { } composition)
                {
                    targets.Add(composition);
                }
                else if (call.Constructor is { } constructor)
                {
                    names.Add(constructor.Name);
                    targets.Add(constructor);
                }
                else if (call.Overload is { } overload)
                {
                    if (overload.Selected is { } selected)
                    {
                        names.Add(selected.Name);
                        targets.Add(selected);
                    }
                }
                else if (call.FactoryName is { } name)
                {
                    names.Add(name);
                    if (call.Extension is { } extension)
                    {
                        if (extension.Target is { } target)
                        {
                            targets.Add(target);
                        }
                    }
                    else if (call.FactoryReceiver is { } receiver)
                    {
                        AddReceiver(receiver, name, call.FactoryArity);
                    }
                    else
                    {
                        foreach (var import in body.Imports)
                        {
                            AddReceiver(import.Receiver, name, call.FactoryArity);
                        }
                    }
                }

                foreach (var argument in call.Arguments)
                {
                    if (argument.Computation is { } nested)
                    {
                        Visit(nested, body);
                    }
                }
            }
            foreach (var child in node.Children)
            {
                Visit(child, body);
            }
        }

        void AddReceiver(FactoryReceiverInfo receiver, string name, int? arity)
        {
            if (receiver.CanContainSourceFactory)
            {
                var ns = receiver.Namespace;
                namespaces.Add(ns);
                if (arity is { } explicitArity)
                {
                    targets.Add(new(ns, name, explicitArity, IsGrouped: true));
                    return;
                }
                for (var i = 0; i <= StepIdentityInfo.MaximumArity; i++)
                {
                    targets.Add(new(ns, name, i, IsGrouped: true));
                }
            }
        }
    }
}
