namespace HotChocolate.CostAnalysis;

/// <summary>
/// Holds the cost of list and object variable values per input type for one evaluation.
/// </summary>
internal struct VariableValueCostCache
{
    private Dictionary<(string VariableName, string TypeName), double>? _costs;

    public void SetCost(string variableName, string typeName, double cost)
    {
        _costs ??= new Dictionary<(string VariableName, string TypeName), double>();
        _costs[(variableName, typeName)] = cost;
    }

    public readonly bool TryGetCost(string variableName, string typeName, out double cost)
    {
        if (_costs is null)
        {
            cost = 0.0;

            return false;
        }

        return _costs.TryGetValue((variableName, typeName), out cost);
    }
}
