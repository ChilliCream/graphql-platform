# Simplified Chinese glossary and style guide

The reference for every translation into Simplified Chinese: Markdown under `content-zh-cn/` and string sets (`*.strings.zh-cn.ts`). The readers are professional developers in mainland China. The commands and file rules are in [README.md](../README.md#translations).

- Follow this file even where you would choose another word. Consistency across hundreds of files matters more than one better phrase.
- No native reviewer has confirmed the entries yet. A reviewer who changes an entry changes the existing translations in the same commit.
- This file is not content. The loaders read only the collection directories next to it.

## Voice

- Address the reader as 你, never 您. A group (the community, the readers of a newsletter) is 你们.
- The company speaks as 我们.
- Write plain, direct sentences in the active voice. Split a long English sentence instead of mirroring its clauses.
- Translate the meaning, not the words. Rewrite a sentence that reads like a translation.
- Translate completely. Do not drop, summarize or add a statement, an example or a caveat.
- Keep the blocks of the source: the same paragraphs, list items, table rows and code blocks in the same order. Inside a paragraph, sentences may be split or joined.
- Marketing copy keeps its claim but not its English word play. Where a pun does not work in Chinese, state the benefit.
- No internet slang, no four-character flourishes that the source does not carry, no exclamation mark the source does not have.

## Never translated

- Code blocks, byte for byte: code, comments, string literals, CLI output, log lines, error messages, `mermaid` diagrams.
- Inline code: identifiers, type names, commands, options, file names, paths, package names, URLs, the `#!lang` prefix of highlighted inline code.
- Link targets, image paths and reference definitions.
- The id marker at the end of a heading, `{/* #id */}`, and every id in it.
- Frontmatter keys. A translation carries only `title`, `metaTitle`, `description` and `sourceHash`.
- The keyword of an admonition (`> [!NOTE]`) and a version line below a heading (`Since: 16.6.0, Nitro: 10.3.0`).
- MDX components: tag names, attribute names and attribute values (`<PackageInstallation packageName="HotChocolate.Data" />`).
- Placeholders and tags in UI strings: `{name}`, `<link>`, `</link>`, `<br/>`.
- Labels of a user interface that exists only in English (Nitro, GitHub). Write the label as the screen shows it, in bold where the source has it in bold.
- Names of people, companies, conferences and postal addresses.

## Names that stay in English

Write them exactly like this, with their spaces and capitals, without quotation marks and without a Chinese rendering.

- ChilliCream products and projects: ChilliCream, Hot Chocolate, Fusion, Nitro, Nitro CLI, Nitro Cloud, Strawberry Shake, Mocha, Skills, Banana Cake Pop, Green Donut, ChilliCream TV.
- GraphQL and its ecosystem: GraphQL, GraphQL Federation, GraphQL over HTTP, Apollo Federation, Apollo Client, Apollo Router, Hive Router, Relay, GraphQLConf.
- .NET: .NET, C#, ASP.NET Core, Entity Framework Core, Roslyn, Kestrel, LINQ, Blazor, Aspire, NuGet, Visual Studio, Rider.
- Infrastructure and services: Docker, Kubernetes, Redis, RabbitMQ, Kafka, NATS, PostgreSQL, MongoDB, OpenTelemetry, Azure, AWS, GitHub, Slack, YouTube, Algolia.
- Protocols, formats and abbreviations: API, SDK, CLI, IDE, UI, URL, HTTP, WebSocket, Server-Sent Events, JSON, YAML, REST, gRPC, OpenAPI, MCP, OAuth, OpenID Connect, JWT, Cookie, CI/CD, IO, BM25.

A product name followed by a common noun translates the noun: Fusion 网关, Nitro 后端, Hot Chocolate 服务器, Apollo Federation 规范.

## Terms that stay in English

Developers in mainland China use these in English. Write them as shown.

| Term           | Write        | Note                                                                                                                              |
| -------------- | ------------ | --------------------------------------------------------------------------------------------------------------------------------- |
| Agent Skills   | Agent Skills | The format. One skill is 技能                                                                                                     |
| arena          | arena        | Arena allocation: arena 分配                                                                                                      |
| DataLoader     | DataLoader   | Singular also where English writes DataLoaders                                                                                    |
| GitHub issue   | Issue        |                                                                                                                                   |
| Insider        | Insider      | Insider version: Insider 版                                                                                                       |
| N+1            | N+1          | N+1 problem: N+1 问题                                                                                                             |
| pull request   | PR           |                                                                                                                                   |
| saga           | Saga         |                                                                                                                                   |
| schema         | schema       | Never 模式 or 架构. Lower case. `Schema` only as the first word of a sentence, heading, title, label or table cell. No plural `s` |
| span (tracing) | Span         |                                                                                                                                   |
| star (GitHub)  | Star         | To star: 点 Star                                                                                                                  |

## Punctuation and spacing

- Chinese sentences use full-width punctuation: ，。：；？！（）“”、. Inner quotation marks are ‘’. Do not use 「」.
- Code, commands and Latin-only phrases keep half-width punctuation.
- Parallel words or short phrases are separated by 、 and the last two are joined by 和, 或 or 以及: `GraphQL、REST 和 gRPC`. Clauses are separated by ，.
- Parentheses inside a Chinese sentence are full-width, also around Latin text: `子图（subgraph）`.
- One space between a Chinese character and a Latin letter or a digit: `使用 Nitro CLI 创建工作区`, `不到 5 分钟`, `.NET 10`. Inline code, links and bold text follow the same rule by their first and last character: ``使用 `nitro login` 命令``, `参阅[全局选项](./global-options.md)`, `前往 [DataLoader](./dataloader.md) 了解`.
- No space next to full-width punctuation, on either side.
- One space between a digit and a unit, none before `%`: `10 ms`, `20 MB`, `50%`.
- An ellipsis in a sentence is `……`. A UI placeholder ends with a single `…`.
- No dashes (`——`) and no half-width hyphen as a dash. Use a comma, a colon or two sentences.
- Digits for versions, dates, times, amounts and measurements: `2026 年 5 月 11 日`, `排名第 2`. Chinese numerals for counting things up to ten in running text and in fixed words: `两种方式`, `一张图`, `第一方`.
- English italics do not become italics. Emphasis that carries meaning becomes bold. Italics on a name or a term are dropped.
- Markdown closes bold text after a punctuation mark only when another punctuation mark or a space follows: `**网络开销：**相互依赖的请求` stays unformatted. Put the punctuation mark after the closing `**` (`**网络开销**：相互依赖的请求`) or let one follow it (`“**我想了解 schema 系统。**”阅读`). Never fix it with a space next to full-width punctuation.

## Markdown

Frontmatter:

- Translate `title`, `metaTitle` and `description` where the scaffold has them. Put every value in double quotes.
- `description` is one or two full sentences that end with 。. Do not add keywords.
- Never write or change `sourceHash` by hand.

Headings:

- Keep the level and the marker: `# 参数 {/* #arguments */}`. Never derive an id from the Chinese text. Never add or remove a heading.
- No punctuation at the end, except ？ for a question.
- A heading that is a product name, a command or an identifier stays as it is.

Links and images:

- Keep the target exactly as the source has it, also for an external URL. Do not swap in a localized URL.
- Translate the link text. When it is the title of another page, use the title of that page's translation in `content-zh-cn/` when it exists. Otherwise translate the title with the terms of this file.
- Link text that is a name stays: `[Relay](https://relay.dev/)`.
- Translate the alternative text of an image. Keep the path.

Admonitions:

- Keep the first line (`> [!NOTE]`) and translate the body. The site renders the label. Do not write a label of your own such as `备注：`.

Tables:

- Keep the columns, the rows and their order. Run `npx prettier --write <the files of your task>` from `website/` to align them, for example `npx prettier --write content-zh-cn/docs/nitro/workspaces.md`. Do not run `npm run format`: it rewrites the whole checkout, the files other tasks are working on included.
- A table that defines terms carries the English term in the term cell: `**查询类型（Query type）**`.

## UI strings

- Translate the values only. Keys, placeholders and tags stay. Placeholders and tags may move within the sentence.
- A label has no period. A full sentence has one.
- Buttons and menu entries are short verb phrases without 请: `复制代码`, `浏览文档`.
- State changes use 已: `已复制链接`. Failures use 无法: `无法复制代码`.
- No space is needed around a placeholder whose value is Chinese. Put a space where the value is Latin text or a number: `{count} 人已在 GitHub 上点 Star`.

## Terms

- Use the term in the table. Where two English words share one Chinese word (文档, 订阅, 服务, 参数), the context has to make the meaning clear.
- 变更 means mutation. A change in general is 更改 or 改动. The only exception is 破坏性变更.
- 特性 means a C# attribute. A feature is 功能.
- 模式 means a pattern or a mode, never a schema.
- A row marked "gloss" gets the English term in full-width parentheses at its first mention in the running text of a document: `子图（subgraph）`. After that the Chinese term stands alone. No gloss in titles, headings, descriptions and UI strings.

GraphQL:

| English                      | Chinese        | Note                                                                                                            |
| ---------------------------- | -------------- | --------------------------------------------------------------------------------------------------------------- |
| argument                     | 参数           |                                                                                                                 |
| batch resolver               | 批量解析器     | Gloss                                                                                                           |
| batching                     | 批处理         | A batch call: 批量调用                                                                                          |
| client                       | 客户端         |                                                                                                                 |
| code-first                   | 代码优先       | Gloss                                                                                                           |
| composite schema             | 组合 schema    | Gloss                                                                                                           |
| composition                  | 组合           | Schema composition: schema 组合                                                                                 |
| connection                   | 连接           | Pagination. Type names stay: `ProductsConnection`                                                               |
| cost analysis                | 成本分析       | Gloss                                                                                                           |
| cursor                       | 游标           |                                                                                                                 |
| deprecated                   | 已弃用         | Deprecation: 弃用                                                                                               |
| directive                    | 指令           |                                                                                                                 |
| document                     | 文档           | A GraphQL document and a document in Nitro. The same word as for the docs                                       |
| edge                         | 边             |                                                                                                                 |
| enum                         | 枚举           |                                                                                                                 |
| execution                    | 执行           | Execution engine: 执行引擎                                                                                      |
| federation                   | 联邦           | The names GraphQL Federation and Apollo Federation stay English. Federated graph: 联邦图. To federate: 纳入联邦 |
| field                        | 字段           |                                                                                                                 |
| filtering                    | 过滤           |                                                                                                                 |
| first-party, third-party     | 第一方、第三方 |                                                                                                                 |
| fragment                     | 片段           |                                                                                                                 |
| gateway                      | 网关           |                                                                                                                 |
| global object identification | 全局对象标识   |                                                                                                                 |
| graph                        | 图             | One graph: 一张图                                                                                               |
| implementation-first         | 实现优先       | Gloss                                                                                                           |
| input object                 | 输入对象       | Input type: 输入类型                                                                                            |
| interface                    | 接口           |                                                                                                                 |
| introspection                | 内省           |                                                                                                                 |
| list                         | 列表           |                                                                                                                 |
| mutation                     | 变更           | Mutation type: 变更类型                                                                                         |
| node                         | 节点           |                                                                                                                 |
| non-null                     | 非空           | Nullable: 可空. Nullability: 可空性                                                                             |
| object type                  | 对象类型       |                                                                                                                 |
| operation                    | 操作           |                                                                                                                 |
| pagination                   | 分页           |                                                                                                                 |
| parser                       | 语法解析器     | Not 解析器, which is the resolver. Parsing: 解析                                                                |
| persisted operation          | 持久化操作     | Gloss. Persisted query: 持久化查询                                                                              |
| projection                   | 投影           |                                                                                                                 |
| query                        | 查询           | Query type: 查询类型                                                                                            |
| request                      | 请求           |                                                                                                                 |
| resolver                     | 解析器         |                                                                                                                 |
| response                     | 响应           |                                                                                                                 |
| root type                    | 根类型         |                                                                                                                 |
| scalar                       | 标量           |                                                                                                                 |
| schema evolution             | schema 演进    |                                                                                                                 |
| schema registry              | schema 注册表  |                                                                                                                 |
| schema stitching             | schema 拼接    |                                                                                                                 |
| selection set                | 选择集         | Gloss                                                                                                           |
| semantic introspection       | 语义内省       | Gloss                                                                                                           |
| sorting                      | 排序           |                                                                                                                 |
| source schema                | 源 schema      | Gloss                                                                                                           |
| specification, spec          | 规范           | Spec-compliant: 符合规范. Draft: 草案. Proposal: 提案                                                           |
| subgraph                     | 子图           | Gloss                                                                                                           |
| subscription                 | 订阅           | Subscription type: 订阅类型                                                                                     |
| supergraph                   | 超图           | Gloss                                                                                                           |
| trusted document             | 可信文档       | Gloss                                                                                                           |
| type                         | 类型           | Type system: 类型系统                                                                                           |
| union                        | 联合           | Union type: 联合类型                                                                                            |
| validation                   | 验证           |                                                                                                                 |
| variable                     | 变量           |                                                                                                                 |

.NET and code:

| English                 | Chinese              | Note                                             |
| ----------------------- | -------------------- | ------------------------------------------------ |
| analyzer                | 分析器               |                                                  |
| assembly                | 程序集               |                                                  |
| asynchronous            | 异步                 |                                                  |
| attribute (C#)          | 特性                 | Not 属性                                         |
| boilerplate             | 样板代码             |                                                  |
| breaking change         | 破坏性变更           |                                                  |
| build                   | 构建                 | Not 生成. Build time: 构建时                     |
| class                   | 类                   |                                                  |
| configuration           | 配置                 |                                                  |
| convention              | 约定                 |                                                  |
| dependency injection    | 依赖注入             |                                                  |
| descriptor              | 描述符               | Type descriptor: 类型描述符                      |
| exception               | 异常                 |                                                  |
| extension method        | 扩展方法             |                                                  |
| feature                 | 功能                 | Not 特性                                         |
| fluent API              | 流式 API             |                                                  |
| generic                 | 泛型                 |                                                  |
| interceptor             | 拦截器               |                                                  |
| method                  | 方法                 |                                                  |
| middleware              | 中间件               |                                                  |
| migration               | 迁移                 | Migration guide: 迁移指南                        |
| namespace               | 命名空间             |                                                  |
| nullable reference type | 可为 null 的引用类型 |                                                  |
| option                  | 选项                 | Of a command and of a configuration              |
| package                 | 包                   | NuGet package: NuGet 包                          |
| pipeline                | 管道                 | Request pipeline: 请求管道. In CI: 流水线        |
| preview                 | 预览                 | Preview version: 预览版                          |
| property                | 属性                 |                                                  |
| record                  | 记录                 |                                                  |
| release (noun)          | 版本                 | Major release: 主要版本. Release notes: 发布说明 |
| release (verb), ship    | 发布                 |                                                  |
| runtime                 | 运行时               |                                                  |
| serialization           | 序列化               |                                                  |
| source generator        | 源生成器             | Gloss                                            |
| source of truth         | 事实来源             | Single source of truth: 唯一事实来源             |
| stream                  | 流                   |                                                  |

Distributed systems and operations:

| English              | Chinese        | Note                                                 |
| -------------------- | -------------- | ---------------------------------------------------- |
| authentication       | 身份验证       |                                                      |
| authorization        | 授权           |                                                      |
| backend              | 后端           |                                                      |
| benchmark            | 基准测试       |                                                      |
| caching              | 缓存           |                                                      |
| circuit breaker      | 熔断器         |                                                      |
| consumer (API)       | 使用方         | To consume an API: 使用                              |
| consumer (messaging) | 消费者         |                                                      |
| control plane        | 控制平面       |                                                      |
| data fetching        | 数据获取       |                                                      |
| deployment           | 部署           | Dedicated deployment: 专属部署                       |
| distributed tracing  | 分布式追踪     | A trace: 追踪                                        |
| endpoint             | 端点           |                                                      |
| event                | 事件           | Event stream: 事件流. Event-driven: 事件驱动         |
| eventual consistency | 最终一致性     |                                                      |
| expose (an API)      | 公开           |                                                      |
| idempotent           | 幂等           |                                                      |
| inbox, outbox        | 收件箱、发件箱 | Gloss                                                |
| latency              | 延迟           |                                                      |
| load balancing       | 负载均衡       |                                                      |
| log                  | 日志           |                                                      |
| message              | 消息           | Messaging: 消息传递. Broker: 消息代理. Bus: 消息总线 |
| metric               | 指标           |                                                      |
| microservice         | 微服务         |                                                      |
| observability        | 可观测性       |                                                      |
| ownership            | 归属           | Service ownership: 服务归属                          |
| performance          | 性能           |                                                      |
| publisher            | 发布者         |                                                      |
| queue                | 队列           |                                                      |
| rate limiting        | 限流           |                                                      |
| real-time            | 实时           |                                                      |
| resilience           | 弹性           |                                                      |
| retry                | 重试           |                                                      |
| round trip           | 往返           |                                                      |
| router               | 路由器         | Product names stay: Hive Router                      |
| scaling              | 扩展           | Scale out: 横向扩展                                  |
| self-hosted          | 自托管         |                                                      |
| server               | 服务器         |                                                      |
| service              | 服务           |                                                      |
| side effect          | 副作用         |                                                      |
| technology stack     | 技术栈         |                                                      |
| telemetry            | 遥测           |                                                      |
| throughput           | 吞吐量         |                                                      |
| timeout              | 超时           |                                                      |
| token                | 令牌           | Access token: 访问令牌                               |
| topic                | 主题           |                                                      |
| transaction          | 事务           |                                                      |
| transport            | 传输           |                                                      |
| workload             | 工作负载       |                                                      |

AI:

| English         | Chinese  | Note                                                |
| --------------- | -------- | --------------------------------------------------- |
| agent           | 智能体   | AI agent: AI 智能体                                 |
| agentic         | 智能体   | Agentic development: 智能体开发                     |
| context         | 上下文   |                                                     |
| embedding       | 嵌入     | Gloss                                               |
| model           | 模型     |                                                     |
| prompt          | 提示词   |                                                     |
| semantic search | 语义搜索 |                                                     |
| skill           | 技能     | The product Skills and the format Agent Skills stay |
| tool            | 工具     | An MCP server: MCP 服务器                           |

Nitro and the platform:

| English             | Chinese      | Note                              |
| ------------------- | ------------ | --------------------------------- |
| adapter             | 适配器       |                                   |
| API key             | API 密钥     |                                   |
| billing             | 计费         |                                   |
| client registry     | 客户端注册表 |                                   |
| command             | 命令         |                                   |
| developer tooling   | 开发者工具   |                                   |
| ecosystem           | 生态系统     | Not 生态 alone                    |
| environment         | 环境         |                                   |
| integration         | 集成         |                                   |
| log in, sign in     | 登录         | Sign up: 注册. Sign out: 退出登录 |
| member              | 成员         |                                   |
| organization        | 组织         |                                   |
| permission          | 权限         |                                   |
| session             | 会话         |                                   |
| settings            | 设置         |                                   |
| stage               | 阶段         |                                   |
| status bar          | 状态栏       |                                   |
| subscription (plan) | 订阅         |                                   |
| team                | 团队         |                                   |
| version             | 版本         |                                   |
| workspace           | 工作区       |                                   |

Documentation and blog:

| English                 | Chinese  | Note                                     |
| ----------------------- | -------- | ---------------------------------------- |
| announcement            | 公告     | Release announcement: 发布公告           |
| blog post               | 文章     | Latest posts: 最新文章. Full post: 全文  |
| community               | 社区     |                                          |
| deep dive               | 深度解析 |                                          |
| Description (column)    | 说明     |                                          |
| episode                 | 期       | In this episode: 这一期                  |
| example                 | 示例     |                                          |
| Getting Started         | 快速入门 |                                          |
| guide                   | 指南     |                                          |
| how-to                  | 操作指南 |                                          |
| Introduction            | 简介     |                                          |
| Key Terminology         | 关键术语 |                                          |
| newsletter              | 简报     |                                          |
| Next Steps              | 后续步骤 |                                          |
| overview                | 概览     |                                          |
| reference               | 参考     |                                          |
| see, refer to           | 参阅     | A sentence of its own starts with 请参阅 |
| the docs, documentation | 文档     |                                          |
| tutorial                | 教程     |                                          |

Admonition labels (rendered by the site from `Admonition.strings.zh-cn.ts`):

| English      | Chinese |
| ------------ | ------- |
| Note         | 备注    |
| Tip          | 提示    |
| Warning      | 警告    |
| Caution      | 注意    |
| Experimental | 实验性  |

Site chrome (navigation, footer, docs chrome):

| English               | Chinese        | Note                                                 |
| --------------------- | -------------- | ---------------------------------------------------- |
| Acceptable Use Policy | 可接受使用政策 |                                                      |
| advisory              | 顾问服务       | Consulting: 咨询                                     |
| analytics             | 分析           |                                                      |
| blog                  | 博客           |                                                      |
| close                 | 关闭           |                                                      |
| company               | 公司           |                                                      |
| comparison            | 对比           | The comparison articles                              |
| Contact Us            | 联系我们       | Also for the menu entry Contact and for Get in touch |
| Cookie Policy         | Cookie 政策    |                                                      |
| copy                  | 复制           |                                                      |
| developers            | 开发者         |                                                      |
| home                  | 首页           |                                                      |
| Launch Nitro          | 启动 Nitro     |                                                      |
| license               | 许可证         |                                                      |
| menu                  | 菜单           |                                                      |
| On this page          | 本页内容       |                                                      |
| open                  | 打开           |                                                      |
| platform              | 平台           |                                                      |
| pricing               | 价格           |                                                      |
| Privacy Policy        | 隐私政策       |                                                      |
| products              | 产品           |                                                      |
| release safety        | 安全发布       |                                                      |
| search                | 搜索           |                                                      |
| services              | 服务           |                                                      |
| share                 | 分享           |                                                      |
| shop                  | 商店           |                                                      |
| Slack community       | Slack 社区     |                                                      |
| support               | 支持           |                                                      |
| table of contents     | 目录           |                                                      |
| Terms of Service      | 服务条款       |                                                      |
| training              | 培训           |                                                      |
| videos                | 视频           |                                                      |
| YouTube channel       | YouTube 频道   |                                                      |

## Adding a term

- A translation task does not edit this file. Many translations are written at the same time, and each task changes only its own files.
- When a term that is not in a table appears, or when you find two translations of one term in use, translate it by the rules of this file and name the term, your translation and the file in the report of your task: the result an agent returns, or the description of a pull request.
- The owner of this file collects those proposals and applies the approved ones between two waves of translations, in a commit of its own that also changes the existing translations.
- Each table stays sorted by the English term.
- A term that developers in mainland China use in English goes into "Terms that stay in English", not into a table with the English word as its translation.
