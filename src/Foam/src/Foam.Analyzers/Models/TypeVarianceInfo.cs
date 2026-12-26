using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Models;

internal readonly record struct TypeVarianceInfo(VarianceKind Kind);
