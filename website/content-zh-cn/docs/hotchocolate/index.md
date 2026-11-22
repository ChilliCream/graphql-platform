---
title: "Hot Chocolate"
metaTitle: "Hot Chocolate：面向 .NET 的 GraphQL 服务器"
description: "Hot Chocolate 是面向 .NET 的开源 GraphQL 服务器，它把你的 C# 类转换为符合规范的 schema，并负责解析、验证和执行。"
sourceHash: "3f274a0363cb7f21"
---

Hot Chocolate 是面向 .NET 的开源 [GraphQL](https://graphql.org/) 服务器。你用 C# 类和方法定义 API 的结构，Hot Chocolate 会把它转换为符合规范的 GraphQL schema。解析、验证、执行和传输都由它负责，你可以专注于领域逻辑。

# 什么是 Hot Chocolate {/* #what-is-hot-chocolate */}

Hot Chocolate 是运行在 [ASP.NET Core](https://learn.microsoft.com/aspnet/core) 之上的 GraphQL 服务器框架。你编写 C# 类型和解析器，Hot Chocolate 把它们转换为 GraphQL schema，根据这个 schema 验证传入的操作，执行这些操作，并通过 HTTP、WebSocket 或 Server-Sent Events 返回结果。

Hot Chocolate 实现了 [GraphQL 2025 规范](https://spec.graphql.org/)以及若干仍处于草案阶段的功能，包括 `@defer`、`@stream` 和 `@requiresOptIn`。在传输方面，它实现了 [GraphQL over HTTP 规范](https://http-spec.graphql.org/September2026/)。它兼容所有符合规范的客户端，包括 [Strawberry Shake](../strawberryshake/index.md)、[Relay](https://relay.dev/) 和 [Apollo Client](https://www.apollographql.com/docs/react/)。

# 如何构建 schema {/* #how-you-build-a-schema */}

Hot Chocolate 支持两种构建 GraphQL schema 的方式。两者的结果相同：一个完全类型化、符合规范的 GraphQL schema。区别在于你如何用 C# 来表达它。

## 实现优先 {/* #implementation-first */}

采用实现优先（implementation-first）方式时，你的 C# 实现就是 GraphQL schema 的唯一事实来源。你用熟悉的 C# 类和 `[QueryType]` 这样的特性来定义 API。构建时，源生成器（source generator）会分析你的代码，并为你创建 GraphQL 类型。你的实现就是你的 schema，所以你可以专注于业务逻辑。你不必手动保持代码与 schema 同步，不必处理 GraphQL 特有的样板代码，也不必用 C# 编写庞大的类型定义。

```csharp
[QueryType]
public static partial class ProductQueries
{
    public static async Task<Product?> GetProductByIdAsync(
        int id,
        CatalogContext db,
        CancellationToken ct)
        => await db.Products.FindAsync([id], ct);
}
```

这种方式与 Meta 构建其 GraphQL 服务器的做法类似。Schema 始终贴近你的领域代码，转换工作则交给工具完成。

## 代码优先 {/* #code-first */}

代码优先（code-first）方式让你使用 Hot Chocolate 的流式类型描述符 API，直接在 C# 中定义 GraphQL 类型和 schema 结构。

```csharp
public class ProductType : ObjectType<Product>
{
    protected override void Configure(IObjectTypeDescriptor<Product> descriptor)
    {
        descriptor
            .Field(p => p.Id)
            .Type<NonNullType<IdType>>();

        descriptor
            .Field(p => p.Name)
            .Type<NonNullType<StringType>>();
    }
}
```

当你需要把 GraphQL schema 的结构与 C# 模型解耦，或者要构建以编程方式生成 schema 的基础设施时，代码优先方式很有用。

两种方式可以在同一个项目中混用。大多数类型可以采用实现优先，只在需要更多控制的特定场景下改用代码优先。

# GraphQL API 安全策略 {/* #graphql-api-security-strategies */}

GraphQL API 通常面向以下两种使用模式之一来设计。

一种是 API 只供你掌控的应用使用（第一方），例如你自己的 Web 应用、移动应用或内部服务，每一个客户端操作都由你定义和管理。

另一种是 API 向外部开发者或合作伙伴开放（第三方），你无法控制他们发送的 GraphQL 操作。

这一区别决定了你如何配置 Hot Chocolate 以及如何运维 GraphQL 服务器。

## 第一方 GraphQL {/* #first-party-graphql */}

第一方 API 只供你自己的应用使用。Meta 内部就是这样构建和运维 GraphQL 的。由于服务器和每一个客户端都由你掌控，你在构建时就知道所有的操作。这让你可以维护一份精确的 schema 使用历史，并严格地只允许经过批准的 GraphQL 操作。

Hot Chocolate 通过**可信文档**（trusted documents）支持这种场景。你在客户端应用的构建过程中提取所有操作，并把它们注册到服务器，服务器只接受预先注册的操作。

- [可信文档](./performance/trusted-documents.md)介绍了完整的工作流程：提取、注册和强制执行。
- [Strawberry Shake](../strawberryshake/index.md) 和 [Relay](https://relay.dev/docs/guides/persisted-queries/) 都支持在构建时提取操作。

将来当你想修改或逐步淘汰 schema 的某些部分时，在动手之前就能知道这项改动会对系统产生什么影响。这对 API 演进来说是一种超能力。

## 第三方 GraphQL {/* #third-party-graphql */}

第三方 API 供组织之外的外部开发者或客户端使用。GitHub 的 GraphQL API 就是一个典型的例子。你发布 schema，外部团队基于它构建应用。由于客户端不受你控制，它们可以发送任何操作。

针对这种场景，Hot Chocolate 提供了**成本分析**（cost analysis）。你为字段和连接分配权重，服务器会在开始执行之前拒绝超出性能预算的操作。

- [成本分析](./security/cost-analysis.md)讲解字段权重、类型成本和预算配置。
- [控制内省](./security/introspection.md)让你可以在生产环境中限制 schema 的可见性。

这两种方式相辅相成。一种常见的做法是同时托管一个公开的 GraphQL API 和一个内部的 GraphQL API。内部 API 使用可信文档严格控制操作，公开 API 则依靠成本分析和其他防护措施来管理外部流量并防止滥用。

# 关键术语 {/* #key-terminology */}

| 术语                              | 定义                                                                                                                                                    |
| --------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Schema**                        | 描述客户端可以查询哪些数据的契约。Hot Chocolate 根据你的 C# 代码生成它。                                                                                |
| **查询类型（Query type）**        | 读操作的根类型。客户端通过这个类型上的字段进入图。                                                                                                      |
| **变更类型（Mutation type）**     | 写操作的根类型。变更按顺序逐个执行，并且预期会产生副作用。                                                                                              |
| **订阅类型（Subscription type）** | 实时操作的根类型。客户端订阅事件，并在事件发生时收到更新。                                                                                              |
| **解析器（Resolver）**            | 为单个字段获取数据的函数。在实现优先方式中，`[QueryType]` 类上的每个公共方法都是一个解析器，无论是第三方 API 还是第一方 API。                           |
| **批量解析器（Batch resolver）**  | 在一次调用中为多个父对象获取数据的解析器，通过减少后端请求的数量来提升性能。适用于解决 N+1 问题和优化数据访问模式。                                     |
| **DataLoader**                    | 一个批处理和缓存层，把多个单独的数据请求合并为一次批量调用，从而消除 N+1 问题。                                                                         |
| **源生成器（Source generator）**  | 一个 Roslyn 源生成器，在构建时检查你的 C# 代码，并生成 schema 注册、解析器管道和 DataLoader 基础设施。                                                  |
| **成本分析（Cost analysis）**     | 一个分析环节，在执行之前评估操作的成本，并拒绝超出所配置限制的操作。基于 [IBM Cost Analysis 规范](https://ibm.github.io/graphql-specs/cost-spec.html)。 |
| **可信文档（Trusted documents）** | 预先注册的操作，服务器按哈希接受它们。不在存储中的操作会被拒绝。也称为持久化操作（persisted operations）。                                              |

# 扩展到单台服务器之外 {/* #scaling-beyond-a-single-server */}

当你的 API 增长到单个服务无法承载时，[Fusion](../fusion/index.md) 让你可以把 schema 拆分到多个独立的服务中。每个服务负责 API 的一部分。网关把它们组合成一个统一的 schema，客户端把它当作单个端点来查询。

Fusion 不是一个独立的产品，它构建在 Hot Chocolate 之上。标准的 Hot Chocolate 服务器无需修改解析器或类型定义，就可以充当 Fusion 子图（subgraph）。你可以先从单台 Hot Chocolate 服务器开始，等到需要独立部署或按团队划分归属边界时，再加入 Fusion。

# 后续步骤 {/* #next-steps */}

接下来去哪里，取决于你的需求：

- “**我想动手构建点东西。**”从[快速入门](./get-started-with-graphql-in-net-core.md)教程开始。不到 5 分钟，你就能创建一个可以运行的 GraphQL 服务器。

- “**我想了解 schema 系统。**”阅读[定义 schema](./defining-a-schema/index.md)。它涵盖查询、变更、订阅以及所有的 GraphQL 类型。

- “**我需要高效地获取数据。**”前往 [DataLoader](./fetching-data/batching/dataloader.md) 了解批处理和缓存，或前往[解析器](./resolvers/index.md)了解完整的解析器 API。

- “**我需要保护我的 API。**”参阅[保护你的 API](./security/index.md)，了解身份验证、授权、成本分析和可信文档。

- “**我要从旧版本迁移。**”阅读[从 v15 到 v16 的迁移指南](./migrating/migrate-from-15-to-16.md)。

- “**我想把 API 拆分到多个服务中。**”参阅 [Fusion](../fusion/index.md)，了解使用网关的分布式 GraphQL。
