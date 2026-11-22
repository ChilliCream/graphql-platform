---
title: "GraphQL Federation 与独立 API 的对比"
metaTitle: "GraphQL Federation 与多个 API 的对比：优势与取舍"
description: "了解 GraphQL Federation 如何把多个 API 统一为一张图，并比较直接集成 API 的方式、性能、服务归属以及各自的取舍。"
sourceHash: "45e87bb20bdf2a53"
---

现代应用很少只依赖一个后端服务。产品信息、客户账户、订单和库存往往分布在不同的系统中，每个系统都公开自己的 API。

客户端可以直接集成这些 API，但随着应用不断增长，跨多个服务协调数据会变得越来越复杂。

GraphQL Federation 提供了另一种做法。它不要求每个客户端都了解并集成各个服务，而是把这些服务汇集成一个统一的 GraphQL API。

**目标不是取代独立的 API，而是让它们作为一张连贯的图协同工作。**

# 使用独立的 API {/* #working-with-individual-apis */}

让客户端直接连接后端 API，往往是最简单的架构。

每个服务通过 REST、GraphQL、gRPC 或其他协议公开自己的能力。客户端与所需的服务通信，并处理返回的响应。

当应用只依赖少数几个服务，或者这些服务公开的功能边界清晰、彼此独立时，这种做法尤其合适。

它还省去了额外的网关或聚合层。

不过，随着服务和客户端的数量增加，应用可能需要了解更多底层架构的细节。

# 集成多个 API 的挑战 {/* #the-challenge-of-integrating-multiple-apis */}

设想一个应用要展示一份订单，其中包含客户信息、所购产品和配送详情。

如果这些信息分布在不同的服务中，客户端可能需要协调多个 API 请求，才能拼出完整的视图。

随着使用这些服务的客户端越来越多，可能会出现以下挑战：

- **多处集成**：每个客户端都必须知道哪些服务提供它所需的数据。
- **重复聚合**：不同的应用可能各自实现服务之间的同一种关系。
- **网络开销**：相互依赖的请求会带来额外的往返，在移动网络上尤其明显。
- **更紧的耦合**：后端 API 的更改可能需要多个客户端同步更新。

这些挑战并不意味着独立 API 是糟糕的架构选择。只有当系统越来越分散、协调数据的责任落到客户端身上时，它们才会出现。

# GraphQL Federation 带来的改变 {/* #how-graphql-federation-changes-the-picture */}

GraphQL Federation 在各自独立开发的服务前面引入了一个统一的 GraphQL API。

每个参与的服务都提供一个源 schema（source schema），描述它提供的类型和字段。Schema 组合把这些定义合并为一个组合 schema（composite schema），GraphQL 网关则负责在它背后的服务之间协调请求。

客户端不必知道哪些服务提供哪部分信息，只需查询一张相互连接的图。

例如，客户端可以通过一个 GraphQL 查询获取订单、订单的客户以及所购产品：

```graphql
query {
  orderById(id: "123") {
    total
    customer {
      name
    }
    items {
      product {
        name
        price
      }
    }
  }
}
```

网关会确定所请求的字段由哪些服务负责，执行必要的操作，并组装成一个响应。

客户端不再需要自己实现这些服务之间的关系。

GraphQL 允许客户端选择所需的字段，因此不同的应用可以使用同一张图，而不必为每个用例提供单独的端点。

**连接服务的复杂性从各个客户端转移到了共享的 API 架构中。**

# 保留现有的服务和 API {/* #keep-your-existing-services-and-apis */}

采用 GraphQL Federation 并不意味着放弃现有的 API 或技术栈。

服务可以继续独立开发、部署和维护。各团队仍然掌管自己的实现、数据库和发布计划。

GraphQL Federation 定义的是这些服务如何参与一张统一的图，而不是规定它们内部必须如何实现。

借助 Fusion，这一点不再局限于 GraphQL 服务。

Fusion 可以把现有的 GraphQL、REST 和 gRPC API 集成到同一张图中，让组织无需把服务重写为 GraphQL 服务器，就能连接用不同技术构建的服务。

因此，对于已经拥有成熟 API 体系、替换现有服务代价高昂或没有必要的组织来说，联邦尤其有价值。

# 联邦不会取代所有 API 交互 {/* #federation-doesn-t-replace-every-api-interaction */}

并非所有交互都适合经过联邦 GraphQL 网关。

对于服务之间的通信、事件处理、批量数据传输，以及需要访问某个特定服务的集成，直接调用 API 仍然很有用。

联邦还会引入额外的基础设施，包括网关和 schema 组合流程。分布式查询可能涉及多个网络请求，需要仔细考虑性能和服务边界。

对于只使用少数几个独立 API 的应用，这些额外的复杂性可能并不值得。

当多个客户端需要访问分布在各自独立归属的服务中的关联数据时，联邦的价值会随之增长。

# GraphQL Federation 与独立 API 一览 {/* #graphql-federation-vs-individual-apis-at-a-glance */}

| 能力       | 独立 API               | GraphQL Federation                |
| ---------- | ---------------------- | --------------------------------- |
| 客户端集成 | 多个服务端点           | 一个统一的 GraphQL API            |
| 数据关系   | 由客户端或集成层协调   | 在图中定义                        |
| 数据获取   | 针对各个服务的请求     | 由客户端选择 GraphQL 字段         |
| 服务归属   | 独立                   | 独立                              |
| API 技术   | REST、GraphQL、gRPC 等 | GraphQL 子图和受支持的 API 连接器 |
| 跨服务执行 | 由使用方或其他服务管理 | 由网关协调                        |
| 运维复杂度 | 没有聚合层，复杂度较低 | 额外的网关和组合基础设施          |

# 什么时候应该使用 GraphQL Federation？ {/* #when-should-you-use-graphql-federation */}

**直接使用独立的 API**：适用于客户端只与少数几个服务交互、数据需求简单，而引入统一的 API 只会增加不必要复杂性的情况。

**考虑 GraphQL Federation**：适用于多个应用需要来自各自独立归属的服务的关联数据，而在每个客户端中分别维护这些关系代价高昂的情况。

这两种做法也可以并存。服务可以继续直接公开自己的 API，同时参与联邦图，供那些受益于统一数据模型的应用使用。

归根结底，联邦是为了让分布式系统更易于使用，同时不牺牲其背后各个服务的独立性。

# 用 Fusion 把你的 API 汇集在一起 {/* #bring-your-apis-together-with-fusion */}

Fusion 是一个高性能的 GraphQL 网关，可以把 GraphQL、REST 和 gRPC API 连接成一张连贯的图。

它同时支持 GraphQL Federation 规范和 Apollo Federation，让组织在把现有服务纳入联邦的同时保住已有的技术投入。

有了 Fusion，团队可以继续独立开发各自的服务，客户端则受益于一个统一、互联的 API。

了解 Fusion 如何把你现有的 API 汇集在一起，或者看看它在我们公开的 GraphQL Federation 基准测试中的表现。

[了解 Fusion](/products/fusion) | [查看基准测试](/benchmarks/graphql-federation)
