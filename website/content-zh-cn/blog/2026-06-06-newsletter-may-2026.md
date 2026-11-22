---
title: "2026 年 5 月简报"
description: "Hot Chocolate 16、Fusion 16、MCP、OpenAPI、语义内省、skillz 等等。阅读本期简报，了解我们在 5 月发布的所有内容以及接下来的计划。"
sourceHash: "31fa49c63ccd1c9d"
---

亲爱的 ChilliCream 社区成员：

距离我们上一个大的平台周期已经过去一年多了，而 5 月没有辜负这份等待。Hot Chocolate 16 和 Fusion 16 都已发布；我们新增了 MCP 和 OpenAPI 适配器；我们推进了语义内省（Semantic Introspection），用于 AI 驱动的 schema 发现；我们在 NuGet 上发布了 `skillz`，帮助你把团队的约定带给 AI 智能体；我们当中的许多人还在 GraphQLConf 2026 上再次见了面。这是我们迄今为止收获最多的月份之一，而成就它的正是正在阅读这份简报的各位。下面是我们发布的内容和接下来的计划。

# Fusion 16 {/* #fusion-16 */}

说到 GraphQL 网关的性能，人们往往只想到 Rust 或 Go。有了 Fusion 16，.NET 也有了自己的故事。

其他厂商为了追求吞吐量，用 Rust 和 Go 重写了网关，而我们留在了 .NET 上。在我们的联邦基准测试中，Fusion 16 目前排名第 2，仅次于 Hive Router。它的表现超过了两个基于 Rust 的路由器和一个 Go 路由器，而当子图（subgraph）带有贴近实际的 IO 延迟时，剩下的差距几乎消失。

这样的性能来自全新的执行引擎。Fusion 16 不再是构建在 Hot Chocolate 之上的扩展。它现在有了自己的架构，其内存模型借鉴了 Rust 风格的 arena 分配：一切都以字节的形式管理，结果通过引用而不是复制来传递，每个请求租用并归还固定大小的内存块。

最终你得到的是一个高速的网关，同时不必放弃 .NET 平台。你的网关仍然是一个运行在 .NET 8、9 和 10 上的 ASP.NET Core 应用。身份验证、配置、弹性和可观测性仍然掌握在你手中，Microsoft 发布的每一项 Kestrel 和运行时改进，你也会自动获得。

阅读全文：[Fusion 16 的新功能](./2026-05-15-fusion-16.md)。

# Hot Chocolate 16 {/* #hot-chocolate-16 */}

Hot Chocolate 16 是我们一年多以来 GraphQL 服务器的第一个主要版本，它触及了服务器最底层的一些部分。我们重新设计了类型系统，收紧了标量契约，改进了批处理，采纳了新的 GraphQL 规范提案，并让默认设置更加安全。

阅读全文：[Hot Chocolate 16 的新功能](./2026-05-11-hot-chocolate-16.md)。

# OpenAPI 适配器 {/* #openapi-adapter */}

每个 GraphQL 项目迟早都会遇到需要 REST 的使用方：合作伙伴的集成、遗留系统，或者不支持 GraphQL 的工具。新的 OpenAPI 适配器让你可以把图中选定的部分公开为 REST 端点，而不必构建和维护第二套 API。

阅读全文：[向 REST 开放你的 GraphQL API](./2026-06-11-open-your-graphql-api-for-the-rest.md)。

# MCP 适配器 {/* #mcp-adapter */}

智能体正在成为 API 的使用方。有了 v16，你可以为它们提供一个直接构建在数据图之上的 MCP 服务器。工具以 GraphQL 操作的形式编写，因此可以复用你已有的 schema、验证、授权和执行管道。

但这还不是全部。新的 MCP 适配器还支持 MCP Apps 标准，因此你可以把 UI 与工具放在一起，直接从 GraphQL 服务器或网关返回更丰富的智能体体验。

阅读全文：[两行代码，从 GraphQL 到 MCP](./2026-05-28-mcp-hotchocolate-fusion.md)。

# skillz {/* #skillz */}

`skillz` 是一个 .NET CLI，用于安装、更新和编写 Agent Skills。你只需把团队的约定打包成一个技能，任何兼容的智能体都会在遇到匹配的任务时加载它，这样你就不必在每个会话中重复解释同样的上下文。它可以通过 `dnx` 一次性运行，就像 `npx` 运行 npm 上的包一样。

除了 CLI，我们还发布了面向我们平台的第一个技能：用于 schema 设计与评审的 `graphql-schema-design`。更多技能即将推出，包括针对 Hot Chocolate v16 后端模式的 `graphql-backend`，以及针对 Green Donut DataLoader 的 `dataloader`。

```shell
dnx skillz add ChilliCream/agent-skills --skill graphql-schema-design
```

阅读公告：[推出 skillz](./2026-06-05-introducing-skillz.md)。

这个 CLI 现已更名为 `skills`；安装方法和命令请参阅最新的 [Skills 文档](../docs/skills/index.md)。

# 语义内省 {/* #semantic-introspection */}

传统的 GraphQL 内省会把 schema 的一切都告诉客户端。这对开发者工具来说很合适，但对于面向大型 API 工作的智能体来说，上下文太多了。语义内省为内省增加了一个搜索层，智能体可以先找到与任务相关的 schema 成员，再获取它所需要的确切定义。

Hot Chocolate 16 和 Fusion 16 通过 `__search` 和 `__definitions` 提供这一能力。默认情况下，schema 使用 BM25 建立索引，因此发现能力可以从小型 schema 扩展到大型企业级的图，而不必在每一轮对话中都把整个 schema 发送给模型。GraphQL 在数据获取方面保持其精确性，而发现过程对 AI 工作流来说也变得切实可行。

借助 Nitro，语义内省可以超越 BM25：为 schema 添加嵌入（embedding）后，智能体可以在你的整个 API 中进行真正的语义搜索。与把完整的 API 描述加载到上下文中相比，这可以大幅降低智能体交互的成本，同时完整保留 GraphQL 的精确性。你第一次可以真正与自己的数据对话。

阅读全文：[语义内省](./2026-04-22-semantic-introspection.md)。

# 来自社区 {/* #from-the-community */}

没有你们，这一切都无法实现。在一个周期内发布两个主要版本，意味着漫长的预览期。有人用真实的工作负载运行这些预览版，有人提交 Issue 帮我们发现了不完善之处，有人发来 PR，还有人公开地与我们争论 schema 设计。正是因为他们，v16 才能在发布第一天就足够稳定。你们的反馈影响了类型系统、标量契约和全新 Fusion 引擎中的实际决策。感谢你们。

能在 GraphQLConf 2026 上当面见到这么多人，我们也非常高兴。把 GitHub 用户名和 Slack 头像与真人对上号，是最棒的部分。一边喝着氮气冷萃咖啡，一边聊联邦、schema 演进和面向智能体的 GraphQL，这是任何发布说明都记录不下来的。

我们很想知道你正在构建什么。如果你用 Hot Chocolate、Fusion 或 Nitro 发布了让你引以为豪的作品，请告诉我们。欢迎到 [Slack](https://slack.chillicream.com) 上分享、提问，和社区的其他成员一起交流。

# 致谢 {/* #thank-you */}

5 月是发布月，但工作还在继续。我们会继续发布更多的 Agent Skills、更多的 v16 文档，以及更多在 .NET 上构建生产级 GraphQL 系统的指导。

感谢每一位帮助我们完成这次发布的人。很高兴能与你们一起构建这一切。

祝好，

ChilliCream 团队
