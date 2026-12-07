namespace HotChocolate.CostAnalysis;

/// <summary>
/// Holds the cost of list and object variable values per input type for one evaluation.
/// </summary>
internal struct VariableValueCostCache
{
    private double _firstCost;
    private string? _firstTypeName;
    private string? _firstVariableName;
    private Dictionary<(string VariableName, string TypeName), double>? _otherCosts;

    public void SetCost(string variableName, string typeName, double cost)
    {
        if (_firstVariableName is null
            || (_firstVariableName == variableName && _firstTypeName == typeName))
        {
            _firstVariableName = variableName;
            _firstTypeName = typeName;
            _firstCost = cost;

            return;
        }

        _otherCosts ??= new Dictionary<(string VariableName, string TypeName), double>();
        _otherCosts[(variableName, typeName)] = cost;
    }

    public readonly bool TryGetCost(string variableName, string typeName, out double cost)
    {
        if (_firstVariableName == variableName && _firstTypeName == typeName)
        {
            cost = _firstCost;

            return true;
        }

        if (_otherCosts is null)
        {
            cost = 0.0;

            return false;
        }

        return _otherCosts.TryGetValue((variableName, typeName), out cost);
    }
}
