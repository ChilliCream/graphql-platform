# Simplified Chinese glossary and style guide

The reference for every translation into Simplified Chinese: Markdown under `content-zh-cn/` and string sets (`*.strings.zh-cn.ts`). The readers are professional developers in mainland China. The commands and file rules are in [README.md](../README.md#translations).

- Follow this file even where you would choose another word. Consistency across hundreds of files matters more than one better phrase.
- No native reviewer has confirmed the entries yet. Every entry is a draft, the ones for prices, plans and services included. A reviewer who changes an entry changes the existing translations in the same commit.
- This file is not content. The loaders read only the collection directories next to it.
- `npm run i18n:lint -- <the files of your task>` checks a translation against the rules of this file that a script can decide. Run it before you hand a translation over. A violation fails the command, and a warning names text for you to judge.
- The term tables are data: the lint and `npm run i18n:terms` read them. [Terms](#terms) describes their columns.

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
- GraphQL and its ecosystem: GraphQL, GraphQL Federation, GraphQL over HTTP, Apollo, Apollo Federation, Apollo Client, Apollo Router, Hive, Hive Router, The Guild, Relay, GraphQLConf.
- .NET: .NET, C#, ASP.NET Core, Entity Framework, Entity Framework Core, EF Core, Roslyn, Kestrel, LINQ, Blazor, Aspire, NuGet, Visual Studio, Rider, Marten, NodaTime.
- Languages and runtimes: TypeScript, JavaScript, Rust, npm, Windows, macOS, Linux.
- Infrastructure and services: Docker, Kubernetes, Redis, RabbitMQ, Kafka, NATS, PostgreSQL, Postgres, SQL Server, SQLite, MongoDB, OpenTelemetry, Azure, Azure Service Bus, AWS, Git, GitHub, Slack, YouTube, Algolia.
- Companies and AI tools: Microsoft, Meta, IBM, Anthropic, Claude, Claude Code, Codex, ChatGPT.
- Protocols, formats and abbreviations: API, SDK, CLI, IDE, UI, URL, URI, HTTP, WebSocket, Server-Sent Events, SSE, JSON, YAML, XML, HTML, SQL, REST, gRPC, OpenAPI, MCP, OAuth, OpenID Connect, JWT, Cookie, CI/CD, CI, CD, IO, BM25, AI, LLM, SDL, CDN, BFF, DI, RFC, SHA, CQRS, AOT, CLR, SSO, SLA, PAT.

A product name followed by a common noun translates the noun: Fusion 网关, Nitro 后端, Hot Chocolate 服务器, Apollo Federation 规范.

## Terms that stay in English

Developers in mainland China use these in English. Write them as shown.

| English        | Write        | Not        | Note                                                                                                          |
| -------------- | ------------ | ---------- | ------------------------------------------------------------------------------------------------------------- |
| Agent Skills   | Agent Skills |            | The format. One skill is 技能                                                                                 |
| arena          | arena        |            | Arena allocation: arena 分配                                                                                  |
| BYOC           | BYOC         |            | Bring your own cloud: 自带云                                                                                  |
| DataLoader     | DataLoader   |            | Singular also where English writes DataLoaders                                                                |
| GitHub issue   | Issue        |            |                                                                                                               |
| ID             | ID           |            | Upper case in running text, also where the source writes `Id` or `id`. Identifier: 标识符                     |
| Insider        | Insider      |            | Insider version: Insider 版                                                                                   |
| N+1            | N+1          |            | N+1 problem: N+1 问题                                                                                         |
| pull request   | PR           |            |                                                                                                               |
| saga           | Saga         |            |                                                                                                               |
| schema         | schema       | 模式、架构 | Lower case. `Schema` only as the first word of a sentence, heading, title, label or table cell. No plural `s` |
| span (tracing) | Span         |            |                                                                                                               |
| star (GitHub)  | Star         |            | To star: 点 Star                                                                                              |

## Punctuation and spacing

- Chinese sentences use full-width punctuation: ，。：；？！（）“”、. Inner quotation marks are ‘’. Do not use 「」 or 『』.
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

## Numbers and prices

- Keep the currency and the amount of the source. Do not convert a price.
- A price that stands alone, in a price tag, a label, a list item or a table cell, keeps the dollar sign before the digits, without a space: `$20`, `$1.15`, `$2,000`. A Chinese character before the sign is followed by a space: `每 GB $1.15`.
- A price inside a sentence is written with 美元 after the amount: `每月 20 美元`, `每 100 万次操作 2 美元`.
- A price that starts at an amount ends with 起: `$400 起`, `每月 400 美元起`.
- A rate names what it is charged for first: `每月 20 美元`, `每 100 万次操作 $2`, `每 GB $1.15`. A table cell may name the period after a slash instead: `$20 / 月`, `$400 / 月起`.
- A large number that the source abbreviates or spells out (`10K`, `1M`, `5 million`, `2 billion`) is written with 万 and 亿: `1 万`, `100 万`, `500 万`, `20 亿`. 千 and 百万 are not used as units.
- An exact figure keeps its digits and the comma that groups thousands: `2,000`, `12,500 次请求`.
- A count takes the measure word Chinese needs: `100 万次操作`, `3 个环境`, `5 个席位`.
- A period of time is written out: `3-day retention` is `保留 3 天`, `24-hour response time` is `24 小时响应时间`.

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
- A row marked "Gloss" gets the English term in full-width parentheses at its first mention in the running text of a document: `子图（subgraph）`. After that the Chinese term stands alone. No gloss in titles, headings, descriptions and UI strings.
- A word without a row is translated by the sentence it stands in.

The columns of a term table are fixed, because `npm run i18n:lint` and `npm run i18n:terms` read them, and `npm run test:i18n` fails for a table of another shape:

- English: the term. A qualifier in parentheses tells two meanings of one word apart, and a comma separates terms that share the row: `release (verb), ship`. An inflection needs no row of its own: `caching` covers cache, caches and cached.
- Chinese (Write in the table of terms that stay in English): the rendering. `、` separates the renderings of a row with several terms.
- Not: renderings that are in use elsewhere and are wrong here, separated by `、`. The lint warns about a translation that has one of them where its source uses the term.
- Note: sentences that end with a period. A sentence of the form `English term: 中文` defines a term that derives from the row, and counts as an entry.

GraphQL:

| English                      | Chinese        | Not                    | Note                                                                                                            |
| ---------------------------- | -------------- | ---------------------- | --------------------------------------------------------------------------------------------------------------- |
| alias                        | 别名           |                        |                                                                                                                 |
| annotation, annotate         | 标注           | 注解                   | Annotated with an attribute is 标注了特性                                                                       |
| argument, parameter          | 参数           |                        |                                                                                                                 |
| batch resolver               | 批量解析器     |                        | Gloss                                                                                                           |
| batching                     | 批处理         |                        | Batch call: 批量调用. Request batching: 请求批处理. Variable batching: 变量批处理                               |
| client                       | 客户端         |                        |                                                                                                                 |
| code-first                   | 代码优先       |                        | Gloss                                                                                                           |
| coercion                     | 强制转换       |                        | Of an input value                                                                                               |
| composite schema             | 组合 schema    | 复合 schema            | Gloss                                                                                                           |
| composition, compose         | 组合           |                        | Schema composition: schema 组合                                                                                 |
| connection                   | 连接           |                        | Pagination. Type names stay: `ProductsConnection`                                                               |
| connector                    | 连接器         |                        |                                                                                                                 |
| contract                     | 契约           | 合约                   | Of an API                                                                                                       |
| cost                         | 成本           |                        | Field cost: 字段成本. Type cost: 类型成本                                                                       |
| cost analysis                | 成本分析       |                        | Gloss                                                                                                           |
| cursor                       | 游标           | 光标                   |                                                                                                                 |
| data requirement             | 数据需求       |                        | What a field needs from another source schema                                                                   |
| data source                  | 数据源         |                        |                                                                                                                 |
| deprecated                   | 已弃用         | 废弃                   | Deprecation: 弃用                                                                                               |
| directive                    | 指令           |                        |                                                                                                                 |
| document                     | 文档           |                        | A GraphQL document and a document in Nitro. The same word as for the docs                                       |
| downstream, upstream         | 下游、上游     |                        |                                                                                                                 |
| edge                         | 边             | 边缘                   | Edge case: 边缘情况                                                                                             |
| entity                       | 实体           |                        | Entity key: 实体键. Entity resolution: 实体解析                                                                 |
| enum                         | 枚举           |                        |                                                                                                                 |
| execution, execute           | 执行           |                        | Execution engine: 执行引擎. Executor: 执行器                                                                    |
| federation                   | 联邦           |                        | The names GraphQL Federation and Apollo Federation stay English. Federated graph: 联邦图. To federate: 纳入联邦 |
| field                        | 字段           |                        |                                                                                                                 |
| filtering                    | 过滤           | 筛选                   |                                                                                                                 |
| first-party, third-party     | 第一方、第三方 |                        |                                                                                                                 |
| fragment                     | 片段           |                        |                                                                                                                 |
| gateway                      | 网关           |                        |                                                                                                                 |
| global object identification | 全局对象标识   |                        |                                                                                                                 |
| graph                        | 图             |                        | One graph: 一张图                                                                                               |
| implementation-first         | 实现优先       |                        | Gloss                                                                                                           |
| incremental delivery         | 增量交付       |                        | Gloss                                                                                                           |
| input object                 | 输入对象       |                        | Input type: 输入类型                                                                                            |
| interface                    | 接口           |                        |                                                                                                                 |
| introspection                | 内省           | 自省                   |                                                                                                                 |
| key                          | 键             |                        | Of an entity and of a cache. A secret key is 密钥                                                               |
| list                         | 列表           |                        |                                                                                                                 |
| lookup                       | 查找           |                        | Gloss. Lookup field: 查找字段. Internal lookup: 内部查找. `@lookup` and `[Lookup]` stay                         |
| merge                        | 合并           |                        |                                                                                                                 |
| mutation                     | 变更           | 突变、变异             | Mutation type: 变更类型                                                                                         |
| node                         | 节点           | 结点                   |                                                                                                                 |
| non-null                     | 非空           |                        | Nullable: 可空. Nullability: 可空性                                                                             |
| object type                  | 对象类型       |                        |                                                                                                                 |
| offset                       | 偏移量         |                        |                                                                                                                 |
| operation                    | 操作           |                        |                                                                                                                 |
| operation plan               | 操作计划       |                        | Query plan: 查询计划. Plan: 计划. Planner: 规划器                                                               |
| pagination                   | 分页           |                        | Cursor pagination: 游标分页. Offset pagination: 偏移分页                                                        |
| parser                       | 语法解析器     | 解析器                 | 解析器 is the resolver. Parsing: 解析                                                                           |
| payload                      | 载荷           | 负载                   | Of a mutation and of a message. Type names stay: `AddProductPayload`                                            |
| persisted operation          | 持久化操作     |                        | Gloss. Persisted query: 持久化查询                                                                              |
| projection                   | 投影           |                        |                                                                                                                 |
| query                        | 查询           |                        | Query type: 查询类型                                                                                            |
| request                      | 请求           |                        |                                                                                                                 |
| resolver                     | 解析器         | 解析程序               | To resolve: 解析                                                                                                |
| response                     | 响应           |                        |                                                                                                                 |
| root type                    | 根类型         |                        | Root field: 根字段                                                                                              |
| scalar                       | 标量           |                        |                                                                                                                 |
| schema evolution             | schema 演进    |                        |                                                                                                                 |
| schema registry              | schema 注册表  | 注册中心               |                                                                                                                 |
| schema stitching             | schema 拼接    |                        | Stitching: 拼接                                                                                                 |
| selection set                | 选择集         |                        | Gloss. Selection: 选择                                                                                          |
| semantic introspection       | 语义内省       |                        | Gloss                                                                                                           |
| sorting                      | 排序           |                        |                                                                                                                 |
| source schema                | 源 schema      |                        | Gloss                                                                                                           |
| specification, spec          | 规范           |                        | Spec-compliant: 符合规范. Draft: 草案. Proposal: 提案                                                           |
| subgraph                     | 子图           |                        | Gloss                                                                                                           |
| subscription, subscribe      | 订阅           |                        | Subscription type: 订阅类型                                                                                     |
| supergraph                   | 超图           | 超级图                 | Gloss                                                                                                           |
| trusted document             | 可信文档       | 受信任文档、可信任文档 | Gloss                                                                                                           |
| type                         | 类型           |                        | Type system: 类型系统                                                                                           |
| union                        | 联合           |                        | Union type: 联合类型                                                                                            |
| validation, validate         | 验证           | 校验                   |                                                                                                                 |
| variable                     | 变量           |                        |                                                                                                                 |
| weight                       | 权重           |                        | Of a field in cost analysis                                                                                     |

.NET and code:

| English                       | Chinese              | Not                  | Note                                                       |
| ----------------------------- | -------------------- | -------------------- | ---------------------------------------------------------- |
| analyzer                      | 分析器               |                      |                                                            |
| application, app              | 应用                 | 应用程序             |                                                            |
| architecture                  | 架构                 |                      | Layered architecture: 分层架构. Architect: 架构师          |
| assembly                      | 程序集               |                      |                                                            |
| asynchronous                  | 异步                 |                      |                                                            |
| attribute (C#)                | 特性                 | 属性                 |                                                            |
| boilerplate                   | 样板代码             | 模板代码             |                                                            |
| breaking change               | 破坏性变更           | 重大更改、破坏性更改 |                                                            |
| build                         | 构建                 | 生成                 | Build time: 构建时                                         |
| builder                       | 构建器               | 生成器               |                                                            |
| class                         | 类                   |                      |                                                            |
| compile                       | 编译                 |                      | Compile time: 编译时                                       |
| configuration, configure      | 配置                 |                      |                                                            |
| constructor                   | 构造函数             | 构造器               |                                                            |
| convention                    | 约定                 | 惯例                 |                                                            |
| declaration, declare          | 声明                 |                      |                                                            |
| default                       | 默认                 | 缺省                 | Default value: 默认值                                      |
| delegate                      | 委托                 |                      | The C# type and the verb                                   |
| dependency                    | 依赖项               |                      |                                                            |
| dependency injection          | 依赖注入             |                      | To inject: 注入                                            |
| descriptor                    | 描述符               | 描述器               | Type descriptor: 类型描述符                                |
| diagnostic                    | 诊断                 |                      | Diagnostic event: 诊断事件                                 |
| exception                     | 异常                 | 例外                 |                                                            |
| explicit, implicit            | 显式、隐式           |                      |                                                            |
| extension                     | 扩展                 |                      | Type extension: 类型扩展. To extend: 扩展                  |
| extension method              | 扩展方法             |                      |                                                            |
| feature                       | 功能                 | 特性                 |                                                            |
| flag                          | 标志                 |                      | Feature flag: 功能开关. The flag of a command is an option |
| fluent API                    | 流式 API             |                      |                                                            |
| generate                      | 生成                 |                      | Code generation: 代码生成. Generator: 生成器               |
| generic                       | 泛型                 | 范型                 |                                                            |
| handler                       | 处理程序             | 处理器、句柄         | Message handler: 消息处理程序                              |
| hash                          | 哈希                 | 散列                 |                                                            |
| hook                          | 钩子                 |                      |                                                            |
| implementation, implement     | 实现                 |                      |                                                            |
| interceptor                   | 拦截器               |                      |                                                            |
| legacy                        | 旧版                 |                      | Legacy system: 遗留系统                                    |
| lifecycle                     | 生命周期             |                      | Service lifetime: 服务生存期                               |
| limit                         | 限制                 |                      |                                                            |
| map                           | 映射                 |                      | A field or a type to another                               |
| metadata                      | 元数据               |                      |                                                            |
| method                        | 方法                 |                      |                                                            |
| middleware                    | 中间件               |                      |                                                            |
| migration, migrate            | 迁移                 |                      | Migration guide: 迁移指南                                  |
| mode                          | 模式                 |                      |                                                            |
| namespace                     | 命名空间             | 名称空间             |                                                            |
| nullable reference type       | 可为 null 的引用类型 |                      |                                                            |
| opt in, opt out               | 选择启用、选择停用   | 选择加入、选择退出   |                                                            |
| option                        | 选项                 |                      | Of a command and of a configuration                        |
| overload                      | 重载                 |                      |                                                            |
| override                      | 重写                 |                      | Of a method. Override a setting: 覆盖                      |
| package                       | 包                   |                      | NuGet package: NuGet 包                                    |
| pattern                       | 模式                 |                      | Design pattern: 设计模式                                   |
| pipeline                      | 管道                 | 管线                 | Request pipeline: 请求管道. CI pipeline: 流水线            |
| preview                       | 预览                 |                      | Preview version: 预览版                                    |
| processor                     | 处理器               |                      |                                                            |
| property                      | 属性                 |                      |                                                            |
| provider                      | 提供程序             | 提供者               | Identity provider: 身份提供商. Cloud provider: 云服务商    |
| record                        | 记录                 |                      |                                                            |
| register, registration        | 注册                 |                      |                                                            |
| release (noun)                | 版本                 |                      | Major release: 主要版本. Release notes: 发布说明           |
| release (verb), ship, publish | 发布                 |                      |                                                            |
| runtime                       | 运行时               |                      |                                                            |
| scope                         | 作用域               |                      | Of a service and of a token. Scoped service: 作用域服务    |
| serialization                 | 序列化               |                      |                                                            |
| source generator              | 源生成器             | 源代码生成器         | Gloss                                                      |
| source of truth               | 事实来源             |                      | Single source of truth: 唯一事实来源                       |
| startup                       | 启动                 |                      |                                                            |
| state                         | 状态                 |                      | State machine: 状态机. State transition: 状态转换          |
| stream                        | 流                   |                      |                                                            |
| stub                          | 存根                 |                      | Entity stub: 实体存根                                      |
| symlink                       | 符号链接             |                      |                                                            |
| tag                           | 标签                 |                      | Of a version and of a build                                |
| warmup                        | 预热                 |                      |                                                            |

Distributed systems and operations:

| English                      | Chinese        | Not                        | Note                                                        |
| ---------------------------- | -------------- | -------------------------- | ----------------------------------------------------------- |
| authentication, authenticate | 身份验证       | 认证                       |                                                             |
| authorization, authorize     | 授权           | 鉴权                       |                                                             |
| backend                      | 后端           |                            |                                                             |
| benchmark                    | 基准测试       |                            |                                                             |
| caching                      | 缓存           |                            |                                                             |
| circuit breaker              | 熔断器         | 断路器                     |                                                             |
| claim                        | 声明           |                            | Of a token                                                  |
| consumer (API)               | 使用方         |                            | To consume an API: 使用                                     |
| consumer (messaging)         | 消费者         |                            | To consume: 消费                                            |
| control plane                | 控制平面       |                            |                                                             |
| correlation                  | 关联           |                            | Correlation ID: 关联 ID                                     |
| credentials                  | 凭据           | 凭证                       |                                                             |
| dashboard                    | 仪表盘         | 仪表板                     |                                                             |
| data fetching                | 数据获取       |                            | To fetch: 获取                                              |
| dead letter                  | 死信           |                            | Dead-letter queue: 死信队列                                 |
| deduplication                | 去重           |                            |                                                             |
| delivery                     | 投递           |                            | Of a message. Redelivery: 重新投递                          |
| deployment, deploy           | 部署           |                            | Dedicated deployment: 专属部署                              |
| dispatch                     | 分发           |                            | Of a message                                                |
| distributed tracing          | 分布式追踪     | 分布式跟踪                 | A trace: 追踪                                               |
| domain                       | 领域           |                            | Of a business. DNS domain: 域名                             |
| endpoint                     | 端点           | 终结点                     |                                                             |
| envelope                     | 信封           |                            | Message envelope: 消息信封                                  |
| event                        | 事件           |                            | Event stream: 事件流. Event-driven: 事件驱动                |
| eventual consistency         | 最终一致性     |                            |                                                             |
| exchange (RabbitMQ)          | 交换机         | 交换器                     |                                                             |
| expose (an API)              | 公开           | 暴露                       |                                                             |
| fault                        | 故障           |                            | Of a message that failed                                    |
| header                       | 标头           | 请求头、响应头、头部、首部 | Request header: 请求标头. Response header: 响应标头         |
| health check                 | 健康检查       | 运行状况检查               |                                                             |
| idempotent                   | 幂等           | 等幂                       |                                                             |
| inbox, outbox                | 收件箱、发件箱 |                            | Gloss                                                       |
| infrastructure               | 基础设施       |                            |                                                             |
| instrumentation              | 插桩           |                            |                                                             |
| latency                      | 延迟           |                            |                                                             |
| load                         | 负载           |                            |                                                             |
| load balancing               | 负载均衡       | 负载平衡                   |                                                             |
| log                          | 日志           |                            |                                                             |
| mediator                     | 中介者         |                            |                                                             |
| message                      | 消息           |                            | Messaging: 消息传递. Broker: 消息代理. Bus: 消息总线        |
| metric                       | 指标           | 度量                       |                                                             |
| microservice                 | 微服务         |                            |                                                             |
| monitoring                   | 监控           | 监视                       |                                                             |
| monolith                     | 单体           |                            |                                                             |
| observability                | 可观测性       | 可观察性                   |                                                             |
| ownership                    | 归属           | 所有权                     | Service ownership: 服务归属                                 |
| partition                    | 分区           |                            |                                                             |
| performance                  | 性能           |                            |                                                             |
| policy (authorization)       | 策略           |                            | Authorization policy: 授权策略. A legal policy is 政策      |
| propagation                  | 传播           |                            | Header propagation: 标头传播                                |
| provisioning                 | 预配           |                            | Auto-provisioning: 自动预配                                 |
| proxy                        | 代理           |                            |                                                             |
| pub/sub                      | 发布/订阅      |                            |                                                             |
| publisher                    | 发布者         |                            |                                                             |
| queue                        | 队列           |                            |                                                             |
| rate limiting                | 限流           | 速率限制                   |                                                             |
| real-time                    | 实时           |                            |                                                             |
| reply                        | 回复           |                            | Request-reply: 请求-回复                                    |
| repository                   | 仓库           | 存储库                     | Of Git. Repository pattern: 仓储模式                        |
| request body                 | 请求体         | 请求正文                   |                                                             |
| resilience                   | 弹性           | 韧性                       |                                                             |
| retry                        | 重试           |                            |                                                             |
| role                         | 角色           |                            | Role-based access: 基于角色的访问控制                       |
| round trip                   | 往返           |                            |                                                             |
| router                       | 路由器         |                            | Product names stay: Hive Router                             |
| routing                      | 路由           |                            | Route: 路由. Routing key: 路由键                            |
| scaling                      | 扩展           |                            | Scale out: 横向扩展                                         |
| scheduling, schedule         | 调度           |                            | Scheduled message: 定时消息                                 |
| self-hosted                  | 自托管         |                            | Self-Hosted plan: 自托管版                                  |
| server                       | 服务器         |                            |                                                             |
| service                      | 服务           |                            | Service discovery: 服务发现                                 |
| side effect                  | 副作用         |                            |                                                             |
| status code                  | 状态码         | 状态代码                   | Error code: 错误码                                          |
| technology stack             | 技术栈         |                            |                                                             |
| telemetry                    | 遥测           |                            |                                                             |
| tenant                       | 租户           |                            | Multi-tenant: 多租户. Single-tenant: 单租户                 |
| throughput                   | 吞吐量         |                            |                                                             |
| timeout                      | 超时           |                            |                                                             |
| token                        | 令牌           |                            | Access token: 访问令牌. Personal access token: 个人访问令牌 |
| topic                        | 主题           |                            |                                                             |
| topology                     | 拓扑           |                            |                                                             |
| transaction                  | 事务           |                            |                                                             |
| transport                    | 传输           |                            |                                                             |
| workflow                     | 工作流程       |                            |                                                             |
| workload                     | 工作负载       |                            |                                                             |

AI:

| English         | Chinese  | Not  | Note                                                                                                                                            |
| --------------- | -------- | ---- | ----------------------------------------------------------------------------------------------------------------------------------------------- |
| agent           | 智能体   | 代理 | AI agent: AI 智能体                                                                                                                             |
| agentic         | 智能体   |      | Agentic development: 智能体开发                                                                                                                 |
| context         | 上下文   |      |                                                                                                                                                 |
| embedding       | 嵌入     |      | Gloss                                                                                                                                           |
| model           | 模型     |      | Of AI and of data. A model that is a way of doing something is 模式. Pricing model: 定价模式. Deployment model: 部署模式. Usage model: 使用模式 |
| prompt          | 提示词   |      |                                                                                                                                                 |
| semantic search | 语义搜索 |      |                                                                                                                                                 |
| skill           | 技能     |      | The product Skills and the format Agent Skills stay                                                                                             |
| tool            | 工具     |      | MCP server: MCP 服务器                                                                                                                          |

Nitro and the platform:

| English                | Chinese      | Not        | Note                                    |
| ---------------------- | ------------ | ---------- | --------------------------------------- |
| account                | 账号         | 帐号、帐户 | The legal pages write 账户              |
| adapter                | 适配器       |            |                                         |
| API key                | API 密钥     |            |                                         |
| archive                | 归档文件     |            | Fusion archive: Fusion 归档文件         |
| audit log              | 审计日志     |            |                                         |
| billing                | 计费         |            |                                         |
| client registry        | 客户端注册表 | 注册中心   |                                         |
| command                | 命令         |            |                                         |
| developer tooling      | 开发者工具   |            |                                         |
| ecosystem              | 生态系统     | 生态       |                                         |
| environment            | 环境         |            |                                         |
| insights               | 洞察         |            |                                         |
| integration, integrate | 集成         |            |                                         |
| log in, sign in        | 登录         | 登陆       | Sign up: 注册. Sign out: 退出登录       |
| managed                | 托管         |            | Fully managed: 全托管                   |
| member                 | 成员         |            |                                         |
| onboarding             | 上手引导     |            |                                         |
| organization           | 组织         |            |                                         |
| pane                   | 窗格         |            |                                         |
| permission             | 权限         |            |                                         |
| promotion (stage)      | 晋升         |            | Stage promotion: 阶段晋升               |
| release channel        | 发布通道     |            | Long-term release channel: 长期发布通道 |
| rollback               | 回滚         |            |                                         |
| session                | 会话         |            |                                         |
| settings               | 设置         |            |                                         |
| single sign-on         | 单点登录     |            | The abbreviation SSO stays              |
| stage                  | 阶段         |            |                                         |
| status bar             | 状态栏       |            |                                         |
| subscription (plan)    | 订阅         |            |                                         |
| tab                    | 标签页       | 选项卡     |                                         |
| team                   | 团队         |            |                                         |
| version                | 版本         |            |                                         |
| workspace              | 工作区       | 工作空间   |                                         |

Pricing and services:

| English                 | Chinese    | Not                | Note                                                                                   |
| ----------------------- | ---------- | ------------------ | -------------------------------------------------------------------------------------- |
| air-gapped              | 物理隔离   | 气隙               | Gloss                                                                                  |
| business day            | 工作日     |                    |                                                                                        |
| compliance              | 合规       |                    |                                                                                        |
| contact sales           | 联系销售   |                    | Talk to us: 联系我们                                                                   |
| custom (price)          | 定制报价   |                    | Elsewhere custom is 自定义                                                             |
| customer                | 客户       | 顾客               |                                                                                        |
| dedicated               | 专属       |                    | Dedicated plan: 专属版. Dedicated instance: 专属实例. Instance size: 实例规格          |
| demo                    | 演示       |                    | Book a demo: 预约演示                                                                  |
| discount                | 折扣       |                    |                                                                                        |
| engagement (consulting) | 合作项目   |                    |                                                                                        |
| enterprise              | 企业       |                    | Enterprise plan: 企业版. Enterprise Support: 企业级支持                                |
| free                    | 免费       |                    | Free plan: 免费版. Free trial: 免费试用. Start for free: 免费开始使用                  |
| incident                | 事故       |                    | Critical incident: 严重事故. Incident response: 事故响应                               |
| ingest                  | 数据摄取量 |                    | To ingest: 摄取                                                                        |
| invoice                 | 账单       | 发票               | A 发票 is a Chinese tax document, which ChilliCream does not issue                     |
| on-premises, on-prem    | 本地部署   |                    |                                                                                        |
| open source             | 开源       |                    |                                                                                        |
| pay as you go           | 按量付费   | 即用即付、现收现付 |                                                                                        |
| plan (pricing)          | 方案       |                    | A plan name ends with 版: 免费版, 专属版. Support plan: 支持方案                       |
| price                   | 价格       |                    | Per month: 每月. A price that starts at an amount ends with 起. See Numbers and prices |
| private deployment      | 私有部署   |                    |                                                                                        |
| procurement             | 采购       |                    |                                                                                        |
| quote (price)           | 报价       |                    |                                                                                        |
| refund                  | 退款       |                    |                                                                                        |
| response time           | 响应时间   |                    |                                                                                        |
| retention               | 保留期     |                    | Data retention: 数据保留期                                                             |
| seat                    | 席位       | 座位               |                                                                                        |
| shared cloud            | 共享云     |                    |                                                                                        |
| spend                   | 消费额     |                    | Minimum monthly spend: 每月最低消费                                                    |
| trial                   | 试用       |                    |                                                                                        |
| unmetered               | 不计量     |                    |                                                                                        |
| usage (consumption)     | 用量       |                    | Usage based: 按用量计费. Volume based: 按规模定价                                      |
| workshop                | 工作坊     | 研讨会             |                                                                                        |

Documentation and blog:

| English                 | Chinese    | Not      | Note                                                               |
| ----------------------- | ---------- | -------- | ------------------------------------------------------------------ |
| announcement            | 公告       |          | Release announcement: 发布公告                                     |
| best practice           | 最佳实践   |          |                                                                    |
| blog post, post         | 文章       |          | Latest posts: 最新文章. Full post: 全文                            |
| Cause (heading)         | 原因       |          |                                                                    |
| community               | 社区       |          |                                                                    |
| Conclusion, Wrap up     | 结语       |          | The last heading of an article                                     |
| deep dive               | 深度解析   |          |                                                                    |
| Description (column)    | 说明       |          |                                                                    |
| episode                 | 期         |          | In this episode: 这一期                                            |
| example                 | 示例       |          |                                                                    |
| Fix (heading)           | 解决方法   |          |                                                                    |
| Getting Started         | 快速入门   |          | The heading and the menu entry. The button Get started is 开始使用 |
| guide                   | 指南       |          |                                                                    |
| How It Works            | 工作原理   |          |                                                                    |
| how-to                  | 操作指南   |          |                                                                    |
| Introduction            | 简介       |          |                                                                    |
| Key Terminology         | 关键术语   |          |                                                                    |
| Learn more              | 了解更多   |          |                                                                    |
| newsletter              | 简报       |          |                                                                    |
| Next Steps              | 后续步骤   |          |                                                                    |
| overview                | 概览       |          |                                                                    |
| Prerequisites           | 前提条件   | 先决条件 |                                                                    |
| reference               | 参考       |          |                                                                    |
| screenshot              | 截图       |          |                                                                    |
| see, refer to           | 参阅       |          | A sentence of its own starts with 请参阅. See also: 另请参阅       |
| Setup (heading)         | 安装与配置 |          |                                                                    |
| step                    | 步骤       |          | Step 1: 第 1 步                                                    |
| Summary                 | 总结       |          |                                                                    |
| Syntax                  | 语法       |          |                                                                    |
| the docs, documentation | 文档       |          |                                                                    |
| Troubleshooting         | 故障排查   | 疑难解答 |                                                                    |
| tutorial                | 教程       |          |                                                                    |
| Usage (heading)         | 用法       |          |                                                                    |
| use case                | 用例       |          |                                                                    |

Admonition labels (rendered by the site from `Admonition.strings.zh-cn.ts`):

| English      | Chinese | Not | Note |
| ------------ | ------- | --- | ---- |
| Caution      | 注意    |     |      |
| Experimental | 实验性  |     |      |
| Note         | 备注    |     |      |
| Tip          | 提示    |     |      |
| Warning      | 警告    |     |      |

Site chrome (navigation, footer, docs chrome):

| English               | Chinese        | Not | Note                                                 |
| --------------------- | -------------- | --- | ---------------------------------------------------- |
| Acceptable Use Policy | 可接受使用政策 |     |                                                      |
| advisory              | 顾问服务       |     | Consulting: 咨询                                     |
| analytics             | 分析           |     |                                                      |
| blog                  | 博客           |     |                                                      |
| close                 | 关闭           |     |                                                      |
| company               | 公司           |     |                                                      |
| comparison            | 对比           |     | The comparison articles                              |
| Contact Us            | 联系我们       |     | Also for the menu entry Contact and for Get in touch |
| Cookie Policy         | Cookie 政策    |     |                                                      |
| copy                  | 复制           |     |                                                      |
| developers            | 开发者         |     |                                                      |
| home                  | 首页           |     |                                                      |
| Launch Nitro          | 启动 Nitro     |     |                                                      |
| license               | 许可证         |     |                                                      |
| menu                  | 菜单           |     |                                                      |
| On this page          | 本页内容       |     |                                                      |
| open                  | 打开           |     |                                                      |
| platform              | 平台           |     |                                                      |
| pricing               | 价格           |     |                                                      |
| Privacy Policy        | 隐私政策       |     |                                                      |
| products              | 产品           |     |                                                      |
| release safety        | 安全发布       |     |                                                      |
| search                | 搜索           |     |                                                      |
| services              | 服务           |     |                                                      |
| share                 | 分享           |     |                                                      |
| shop                  | 商店           |     |                                                      |
| Slack community       | Slack 社区     |     |                                                      |
| support               | 支持           |     |                                                      |
| table of contents     | 目录           |     |                                                      |
| Terms of Service      | 服务条款       |     |                                                      |
| training              | 培训           |     |                                                      |
| videos                | 视频           |     |                                                      |
| YouTube channel       | YouTube 频道   |     |                                                      |

## Adding a term

The owner of this file is whoever plans a wave of translations. Nobody else edits it: many translations are written at the same time, and each task changes only its own files.

1. Before a wave, the owner runs `npm run i18n:terms` from `website/`, for all English content or for the files of the wave (`npm run i18n:terms -- content/docs/fusion`). It lists the frequent words and two-word phrases of the English sources that no row, no derived term of a note and no name of this file covers. `--min <count>` sets the fewest uses that are listed and `--json` prints the list as data.
2. The owner decides each term at the top of the list. A term that needs one rendering in every file gets a row, in its table and in the order of the English term. A term that developers in mainland China use in English goes into "Terms that stay in English". A name goes into "Names that stay in English" and into `ENGLISH_NAMES` in `scripts/i18n/eslint-no-hardcoded-copy.mjs`, which `npm run test:i18n` compares with this file. A word that a translator renders by the sentence, or that has one obvious rendering (file, user), is added to `ORDINARY_WORDS` in `scripts/i18n/common-words.mjs`, so that the list keeps showing only what is undecided. The owner repeats this until the top of the list is empty.
3. During a wave, a translation task does not edit this file. When a term that is not in a table appears, or when two renderings of one term are in use, the task translates it by the rules of this file and names the term, its rendering and the file in its report: the result an agent returns, or the description of a pull request.
4. Between two waves, the owner collects those proposals and decides them. An approved term gets its row. When the approved rendering replaces one that translations already use, the replaced rendering goes into the Not column of the row.
5. In the same commit the owner changes the existing translations. `npm run i18n:lint`, without a file, checks every translation and reports each file whose source uses the term and that still has the replaced rendering as a `banned-rendering` warning, with its lines. The commit is ready when the lint prints no such warning for the term.
6. `npm run test:i18n` fails when a table no longer has the fixed columns or is no longer sorted by its English term, so run it after every change to this file.
