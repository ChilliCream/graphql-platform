using System.Globalization;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Reads one application of the <c>@source</c> or <c>@connect</c> directive against the
/// argument set that is shared by all connect versions.
/// </summary>
internal sealed class ConnectApplicationReader
{
    private readonly MutableSchemaDefinition _schema;
    private readonly ICompositionLog _log;
    private readonly Directive _directive;
    private readonly SchemaCoordinate? _coordinate;
    private readonly string _location;
    private int _errorCount;

    public ConnectApplicationReader(
        MutableSchemaDefinition schema,
        ICompositionLog log,
        Directive directive,
        SchemaCoordinate? coordinate)
    {
        _schema = schema;
        _log = log;
        _directive = directive;
        _coordinate = coordinate;
        _location = coordinate?.ToString() ?? schema.Name;
    }

    /// <summary>
    /// Reads the application as a <c>@source</c> application.
    /// </summary>
    /// <returns>
    /// The application, or <c>null</c> when an error was written to the log.
    /// </returns>
    public SourceApplication? ReadSource()
    {
        string? name = null;
        SourceHttp? http = null;
        ConnectErrors? errors = null;
        string? isSuccess = null;

        foreach (var argument in _directive.Arguments)
        {
            switch (argument.Name)
            {
                case "name":
                    name = ReadString(argument.Value, "name");
                    break;

                case "http":
                    http = ReadSourceHttp(argument.Value);
                    break;

                case "errors":
                    errors = ReadErrors(argument.Value, "errors");
                    break;

                case "isSuccess":
                    isSuccess = ReadString(argument.Value, "isSuccess");
                    break;

                default:
                    UnknownArgument(argument.Name);
                    break;
            }
        }

        return _errorCount == 0 ? new SourceApplication(name, http, errors, isSuccess) : null;
    }

    /// <summary>
    /// Reads the application as a <c>@connect</c> application.
    /// </summary>
    /// <returns>
    /// The application, or <c>null</c> when an error was written to the log.
    /// </returns>
    public ConnectApplication? ReadConnect()
    {
        string? source = null;
        string? id = null;
        ConnectHttp? http = null;
        ConnectBatch? batch = null;
        ConnectErrors? errors = null;
        string? selection = null;
        bool? entity = null;
        string? isSuccess = null;

        foreach (var argument in _directive.Arguments)
        {
            switch (argument.Name)
            {
                case "source":
                    source = ReadString(argument.Value, "source");
                    break;

                case "id":
                    id = ReadString(argument.Value, "id");
                    break;

                case "http":
                    http = ReadConnectHttp(argument.Value);
                    break;

                case "batch":
                    batch = ReadBatch(argument.Value);
                    break;

                case "errors":
                    errors = ReadErrors(argument.Value, "errors");
                    break;

                case "selection":
                    selection = ReadString(argument.Value, "selection");
                    break;

                case "entity":
                    entity = ReadBoolean(argument.Value, "entity");
                    break;

                case "isSuccess":
                    isSuccess = ReadString(argument.Value, "isSuccess");
                    break;

                default:
                    UnknownArgument(argument.Name);
                    break;
            }
        }

        return _errorCount == 0
            ? new ConnectApplication(
                _coordinate!.Value,
                source,
                id,
                http,
                batch,
                errors,
                selection,
                entity.GetValueOrDefault(),
                isSuccess,
                entity.HasValue)
            : null;
    }

    private SourceHttp? ReadSourceHttp(IValueNode value)
    {
        if (!TryReadObject(value, "http", isNullAllowed: false, out var http))
        {
            return null;
        }

        string? baseUrl = null;
        IReadOnlyList<ConnectHeader> headers = [];
        string? path = null;
        string? queryParams = null;

        foreach (var field in http.Fields)
        {
            var fieldPath = $"http.{field.Name.Value}";

            switch (field.Name.Value)
            {
                case "baseURL":
                    baseUrl = ReadString(field.Value, fieldPath);
                    break;

                case "headers":
                    headers = ReadHeaders(field.Value, fieldPath);
                    break;

                case "path":
                    path = ReadString(field.Value, fieldPath);
                    break;

                case "queryParams":
                    queryParams = ReadString(field.Value, fieldPath);
                    break;

                default:
                    UnknownArgument(fieldPath);
                    break;
            }
        }

        return new SourceHttp(baseUrl, headers, path, queryParams);
    }

    private ConnectHttp? ReadConnectHttp(IValueNode value)
    {
        if (!TryReadObject(value, "http", isNullAllowed: false, out var http))
        {
            return null;
        }

        var errorCountBefore = _errorCount;
        ConnectHttpMethod method = default;
        string? url = null;
        var methodCount = 0;
        string? body = null;
        IReadOnlyList<ConnectHeader> headers = [];
        string? path = null;
        string? queryParams = null;

        foreach (var field in http.Fields)
        {
            var fieldPath = $"http.{field.Name.Value}";

            switch (field.Name.Value)
            {
                case "GET":
                    ReadMethod(field, fieldPath, ConnectHttpMethod.Get);
                    break;

                case "POST":
                    ReadMethod(field, fieldPath, ConnectHttpMethod.Post);
                    break;

                case "PUT":
                    ReadMethod(field, fieldPath, ConnectHttpMethod.Put);
                    break;

                case "PATCH":
                    ReadMethod(field, fieldPath, ConnectHttpMethod.Patch);
                    break;

                case "DELETE":
                    ReadMethod(field, fieldPath, ConnectHttpMethod.Delete);
                    break;

                case "body":
                    body = ReadString(field.Value, fieldPath);
                    break;

                case "headers":
                    headers = ReadHeaders(field.Value, fieldPath);
                    break;

                case "path":
                    path = ReadString(field.Value, fieldPath);
                    break;

                case "queryParams":
                    queryParams = ReadString(field.Value, fieldPath);
                    break;

                default:
                    UnknownArgument(fieldPath);
                    break;
            }
        }

        if (_errorCount != errorCountBefore)
        {
            return null;
        }

        if (methodCount != 1 || url is null)
        {
            _errorCount++;
            _log.Write(
                ConnectLogEntryHelper.InvalidHttpMethod(
                    _directive.Name,
                    _location,
                    _coordinate,
                    _schema));
            return null;
        }

        return new ConnectHttp(method, url, body, headers, path, queryParams);

        void ReadMethod(ObjectFieldNode field, string fieldPath, ConnectHttpMethod fieldMethod)
        {
            var template = ReadString(field.Value, fieldPath);

            if (template is not null)
            {
                methodCount++;
                method = fieldMethod;
                url = template;
            }
        }
    }

    private ConnectBatch? ReadBatch(IValueNode value)
    {
        if (!TryReadObject(value, "batch", isNullAllowed: true, out var batch))
        {
            return null;
        }

        int? maxSize = null;

        foreach (var field in batch.Fields)
        {
            var fieldPath = $"batch.{field.Name.Value}";

            switch (field.Name.Value)
            {
                case "maxSize":
                    maxSize = ReadInt(field.Value, fieldPath);
                    break;

                default:
                    UnknownArgument(fieldPath);
                    break;
            }
        }

        return new ConnectBatch(maxSize);
    }

    private ConnectErrors? ReadErrors(IValueNode value, string path)
    {
        if (!TryReadObject(value, path, isNullAllowed: true, out var errors))
        {
            return null;
        }

        string? message = null;
        string? extensions = null;

        foreach (var field in errors.Fields)
        {
            var fieldPath = $"{path}.{field.Name.Value}";

            switch (field.Name.Value)
            {
                case "message":
                    message = ReadString(field.Value, fieldPath);
                    break;

                case "extensions":
                    extensions = ReadString(field.Value, fieldPath);
                    break;

                default:
                    UnknownArgument(fieldPath);
                    break;
            }
        }

        return new ConnectErrors(message, extensions);
    }

    private List<ConnectHeader> ReadHeaders(IValueNode value, string path)
    {
        var headers = new List<ConnectHeader>();

        switch (value)
        {
            case NullValueNode:
                break;

            case ListValueNode list:
                foreach (var item in list.Items)
                {
                    if (ReadHeader(item, path) is { } header)
                    {
                        headers.Add(header);
                    }
                }

                break;

            default:
                if (ReadHeader(value, path) is { } single)
                {
                    headers.Add(single);
                }

                break;
        }

        return headers;
    }

    private ConnectHeader? ReadHeader(IValueNode value, string path)
    {
        if (!TryReadObject(value, path, isNullAllowed: false, out var header))
        {
            return null;
        }

        string? name = null;
        string? from = null;
        string? headerValue = null;

        foreach (var field in header.Fields)
        {
            var fieldPath = $"{path}.{field.Name.Value}";

            switch (field.Name.Value)
            {
                case "name":
                    name = ReadString(field.Value, fieldPath);
                    break;

                case "from":
                    from = ReadString(field.Value, fieldPath);
                    break;

                case "value":
                    headerValue = ReadHeaderValue(field.Value, fieldPath);
                    break;

                default:
                    UnknownArgument(fieldPath);
                    break;
            }
        }

        return new ConnectHeader(name, from, headerValue);
    }

    private string? ReadHeaderValue(IValueNode value, string path)
    {
        if (value is not ListValueNode list)
        {
            return ReadString(value, path);
        }

        var values = new List<string>(list.Items.Count);

        foreach (var item in list.Items)
        {
            if (item is StringValueNode text)
            {
                values.Add(text.Value);
            }
            else
            {
                InvalidArgument(path);
                return null;
            }
        }

        return string.Join(", ", values);
    }

    private bool TryReadObject(
        IValueNode value,
        string path,
        bool isNullAllowed,
        out ObjectValueNode result)
    {
        if (value is ObjectValueNode objectValue)
        {
            result = objectValue;
            return true;
        }

        if (!isNullAllowed || value is not NullValueNode)
        {
            InvalidArgument(path);
        }

        result = null!;
        return false;
    }

    private string? ReadString(IValueNode value, string path)
    {
        switch (value)
        {
            case StringValueNode text:
                return text.Value;

            case NullValueNode:
                return null;

            default:
                InvalidArgument(path);
                return null;
        }
    }

    private bool? ReadBoolean(IValueNode value, string path)
    {
        switch (value)
        {
            case BooleanValueNode boolean:
                return boolean.Value;

            case NullValueNode:
                return null;

            default:
                InvalidArgument(path);
                return null;
        }
    }

    private int? ReadInt(IValueNode value, string path)
    {
        switch (value)
        {
            case IntValueNode number
                when int.TryParse(
                    number.Value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var result):
                return result;

            case NullValueNode:
                return null;

            default:
                InvalidArgument(path);
                return null;
        }
    }

    private void UnknownArgument(string name)
    {
        _errorCount++;
        _log.Write(
            ConnectLogEntryHelper.UnknownArgument(
                name,
                _directive.Name,
                _location,
                _coordinate,
                _schema));
    }

    private void InvalidArgument(string name)
    {
        _errorCount++;
        _log.Write(
            ConnectLogEntryHelper.InvalidArgument(
                name,
                _directive.Name,
                _location,
                _coordinate,
                _schema));
    }
}
