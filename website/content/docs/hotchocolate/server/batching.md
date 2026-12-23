---
title: Batching
description: "Execute multiple GraphQL operations in a single HTTP request with Hot Chocolate batching: variable batching, request batching, and streamed batch results."
---

Batching lets you send and execute multiple GraphQL operations in a single HTTP request. Hot Chocolate supports two forms of batching: **variable batching** and **request batching**. Both deliver results as a stream, so the client receives each result as soon as it is ready without waiting for the entire batch to complete.

Variable batching is based on an [open proposal](https://github.com/graphql/graphql-over-http/pull/307) to the [GraphQL over HTTP specification](https://http-spec.graphql.org/September2026/).

# Enabling Batching

Variable batching is enabled by default. Request batching is disabled by default. You configure the allowed types through the `AllowedBatching` flags enum using `ModifyServerOptions`. To disable all batching:

```csharp
builder
    .AddGraphQL()
    .ModifyServerOptions(o => o.Batching = AllowedBatching.None);
```

You can combine flags to enable multiple batching modes:

```csharp
builder
    .AddGraphQL()
    .ModifyServerOptions(o => o.Batching =
        AllowedBatching.VariableBatching | AllowedBatching.RequestBatching);
```

To enable all batching modes at once:

```csharp
builder
    .AddGraphQL()
    .ModifyServerOptions(o => o.Batching = AllowedBatching.All);
```

> [!NOTE]
> Calling `AddSourceSchemaDefaults()` on a Fusion subgraph enables both variable batching and request batching.

## Batch Size Limits

The maximum number of operations in a single batch defaults to **1024**. You can adjust this limit:

```csharp
builder
    .AddGraphQL()
    .ModifyServerOptions(o => o.MaxBatchSize = 2048);
```

A `MaxBatchSize` of `0` means unlimited.

The documents of a request batch can have **500,000** syntax nodes together. Change this limit with the [parser option](../security/request-limits.md#parser-limits) `MaxAllowedNodesPerBatch`.

See [Cost Analysis](../security/cost-analysis.md#rejections-and-http-status) for how cost limits apply to a batch.

# Variable Batching

Variable batching lets you execute a **single operation multiple times** with different sets of variables. Instead of sending `variables` as an object, you send it as an array of objects:

```json
{
  "query": "query getHero { hero { name } }",
  "operationName": "getHero",
  "id": "W5vrrAIypCbniaIYeroNnw==",
  "variables": [
    {
      "a": 1,
      "b": "abc"
    },
    {
      "a": 2,
      "b": "def"
    }
  ],
  "extensions": {
    "a": 1,
    "b": "abc"
  }
}
```

The operation executes once per variable set. Each result in the response stream includes a `variableIndex` (0-based) so the client can match results back to their corresponding variable set:

```jsonl
{ "data": { "hero": { "name": "R2-D2" } }, "variableIndex": 0 }
{ "data": { "hero": { "name": "Luke Skywalker" } }, "variableIndex": 1 }
```

Results are delivered out of order. Whichever variable set finishes first is streamed to the client first. The `variableIndex` field is how the client correlates each result back to its input.

The array must contain at least one variable set. The server refuses `"variables": []` before execution, and refuses a request batch that contains such an entry as a whole. The response is HTTP 400, or 422 under the `September2026` transport version; under the `Legacy` transport version, an `application/json` response stays HTTP 200.

# Request Batching

Request batching lets you send a JSON array of independent GraphQL operations in a single HTTP request. Each entry in the array is a complete operation with its own query, variables, and operation name.

Individual entries in the array can also use variable batching by providing `variables` as an array:

```json
[
  {
    "query": "query getHero { hero { name } }",
    "operationName": "getHero",
    "id": "W5vrrAIypCbniaIYeroNnw==",
    "variables": {
      "a": 1,
      "b": "abc"
    },
    "extensions": {
      "a": 1,
      "b": "abc"
    }
  },
  {
    "query": "query getHero { hero { name } }",
    "operationName": "getHero",
    "id": "W5vrrAIypCbniaIYeroNnw==",
    "variables": [
      {
        "a": 1,
        "b": "abc"
      },
      {
        "a": 2,
        "b": "def"
      }
    ],
    "extensions": {
      "a": 1,
      "b": "abc"
    }
  }
]
```

Each result includes a `requestIndex` (0-based) that identifies which entry in the request array it belongs to. When an entry uses variable batching, its results also include a `variableIndex`:

```jsonl
{ "data": { "hero": { "name": "R2-D2" } }, "requestIndex": 1, "variableIndex": 0 }
{ "data": { "hero": { "name": "Han Solo" } }, "requestIndex": 0 }
{ "data": { "hero": { "name": "Luke Skywalker" } }, "requestIndex": 1, "variableIndex": 1 }
```

Like variable batching, results are delivered out of order. In the example above, the second request (index 1) returned its first variable result before the first request (index 0) completed. The `requestIndex` and `variableIndex` fields let the client reassemble the results correctly.

# Response Formats

Batch results are delivered as a result stream. Hot Chocolate streams result data back to your client as soon as each item in the batch has been executed.

The response transport is selected via the `Accept` header:

| Accept header       | Transport  | Content-Type        |
| ------------------- | ---------- | ------------------- |
| `multipart/mixed`   | Multipart  | `multipart/mixed`   |
| `text/event-stream` | SSE        | `text/event-stream` |
| `application/jsonl` | JSON Lines | `application/jsonl` |

If no streaming `Accept` header is provided, the default is `multipart/mixed`.

**JSON Lines** (`application/jsonl`) is well-suited for batch responses. Each result is written as a single line of JSON, making it straightforward for clients to parse results incrementally:

```text
{"requestIndex":0,"data":{"hero":{"name":"R2-D2"}}}
{"requestIndex":1,"data":{"hero":{"name":"Luke Skywalker"}}}
```

If you are using a JavaScript client, consider:

- [meros](https://github.com/maraisr/meros) for handling `multipart/mixed` responses
- [graphql-sse](https://github.com/enisdenjo/graphql-sse) for handling `text/event-stream` responses

For more details about streaming transports, see [HTTP Transport](./http-transport.md#streaming-transports).

# Next Steps

- [HTTP Transport](./http-transport.md) for details on streaming transports and incremental delivery.
- [Persisted Operations](../performance/trusted-documents.md) for reducing request payload size.
- [Migrate from v15 to v16](../migrating/migrate-from-15-to-16.md#request-batching-is-now-disabled-by-default) for the batching migration details.

<!-- spell-checker:ignore Cbnia, Yero -->
