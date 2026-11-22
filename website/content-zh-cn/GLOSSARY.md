# Simplified Chinese glossary and style guide

Status: draft. The glossary owner confirms or changes every entry before translation at scale starts. Until then translators follow this file, so that the first translations agree with each other.

This file is not content. The loaders read only the collection directories next to it.

## Voice

- Address the reader as 你, not 您.
- Write plain, direct sentences. Prefer the active voice and short sentences over a literal rendering of long English ones.
- Translate the meaning, not the words. A sentence that reads like a translation is rewritten.
- Marketing copy keeps its claim but not its English word play. If a pun does not work in Chinese, state the benefit.

## What stays as it is

- Product and company names: ChilliCream, Hot Chocolate, Fusion, Nitro, Strawberry Shake, Mocha, Skills, Banana Cake Pop, Green Donut, GraphQL, .NET, ASP.NET Core, Entity Framework, OpenTelemetry, NuGet, GitHub.
- Code, commands, option names, file names, paths, package names and type names, inside and outside code blocks.
- Link targets and image paths. Translate the link text and the alternative text only.
- The id at the end of a heading, `{/* #id */}`, and every id in it.
- Frontmatter keys, and every frontmatter value except `title`, `metaTitle` and `description`.
- Placeholders and tags in UI strings: `{name}`, `<link>`, `</link>`, `<br/>`. They may move within the sentence.
- Names of people.

## Punctuation and spacing

- Chinese sentences use full-width punctuation: ，。：；？！（）“”.
- Code, commands and Latin-only phrases keep half-width punctuation.
- Put one space between Chinese characters and Latin letters or digits: `使用 Nitro CLI 创建工作区`. No space next to full-width punctuation.
- Use Arabic digits. Keep units and versions as written: `.NET 10`, `16.6`.
- Do not use italics for emphasis. Use bold where the English text emphasizes.
- Put full-width punctuation after the closing `**` of bold text, not before it: `**网络开销**：相互依赖的请求`. Markdown does not close bold text between a punctuation mark and a character, and the space that would fix it is not allowed next to full-width punctuation.

## Terms

On the first mention in a document a term may be followed by the English term in parentheses, for example 子图（subgraph）. After that use the Chinese term alone.

| English              | Chinese    | Note                                                                               |
| -------------------- | ---------- | ---------------------------------------------------------------------------------- |
| agent                | 智能体     | AI agent: AI 智能体                                                                |
| API key              | API 密钥   |                                                                                    |
| argument             | 参数       |                                                                                    |
| authentication       | 身份验证   |                                                                                    |
| backend              | 后端       |                                                                                    |
| benchmark            | 基准测试   |                                                                                    |
| Caution (admonition) | 小心       |                                                                                    |
| client               | 客户端     |                                                                                    |
| command              | 命令       |                                                                                    |
| community            | 社区       |                                                                                    |
| composition          | 组合       | Schema composition: 模式组合                                                       |
| DataLoader           | DataLoader | Not translated                                                                     |
| deep dive            | 深度解析   |                                                                                    |
| deployment           | 部署       | Dedicated deployment: 专属部署                                                     |
| developer tooling    | 开发者工具 |                                                                                    |
| directive            | 指令       |                                                                                    |
| document             | 文档       | A document in Nitro. The same word as for the docs                                 |
| ecosystem            | 生态系统   | Not 生态 alone                                                                     |
| endpoint             | 端点       |                                                                                    |
| enum                 | 枚举       |                                                                                    |
| environment          | 环境       |                                                                                    |
| Experimental         | 实验性     |                                                                                    |
| federation           | 联邦       | GraphQL Federation stays English, in upper and lower case: GraphQL Federation 平台 |
| field                | 字段       |                                                                                    |
| filtering            | 过滤       |                                                                                    |
| fragment             | 片段       |                                                                                    |
| gateway              | 网关       |                                                                                    |
| graph                | 图         | One graph: 一张图                                                                  |
| input object         | 输入对象   |                                                                                    |
| interface            | 接口       |                                                                                    |
| introspection        | 内省       |                                                                                    |
| log in, sign in      | 登录       |                                                                                    |
| middleware           | 中间件     |                                                                                    |
| mutation             | 变更       |                                                                                    |
| Note (admonition)    | 注意       |                                                                                    |
| observability        | 可观测性   |                                                                                    |
| operation            | 操作       |                                                                                    |
| organization         | 组织       |                                                                                    |
| package              | 包         |                                                                                    |
| pagination           | 分页       |                                                                                    |
| performance          | 性能       |                                                                                    |
| persisted operation  | 持久化操作 |                                                                                    |
| projection           | 投影       |                                                                                    |
| query                | 查询       |                                                                                    |
| release              | 发布       | Release announcement: 发布公告                                                     |
| request              | 请求       |                                                                                    |
| resolver             | 解析器     |                                                                                    |
| response             | 响应       |                                                                                    |
| router               | 路由器     |                                                                                    |
| scalar               | 标量       |                                                                                    |
| schema               | 模式       | To confirm: many Chinese texts keep `schema`                                       |
| self-hosted          | 自托管     |                                                                                    |
| server               | 服务器     |                                                                                    |
| service              | 服务       |                                                                                    |
| session              | 会话       |                                                                                    |
| sorting              | 排序       |                                                                                    |
| source schema        | 源模式     |                                                                                    |
| status bar           | 状态栏     |                                                                                    |
| subgraph             | 子图       |                                                                                    |
| subscription         | 订阅       |                                                                                    |
| team                 | 团队       |                                                                                    |
| technology stack     | 技术栈     |                                                                                    |
| the docs             | 文档       |                                                                                    |
| Tip (admonition)     | 提示       |                                                                                    |
| tutorial             | 教程       |                                                                                    |
| type                 | 类型       |                                                                                    |
| union                | 联合       |                                                                                    |
| version              | 版本       |                                                                                    |
| Warning (admonition) | 警告       |                                                                                    |
| workspace            | 工作区     |                                                                                    |

Terms of the site chrome (navigation, footer, docs chrome):

| English               | Chinese        | Note                                                 |
| --------------------- | -------------- | ---------------------------------------------------- |
| Acceptable Use Policy | 可接受使用政策 |                                                      |
| advisory              | 咨询           |                                                      |
| agentic development   | 智能体开发     |                                                      |
| analytics             | 分析           |                                                      |
| blog                  | 博客           | A post is 文章. Latest posts: 最新文章               |
| close                 | 关闭           |                                                      |
| company               | 公司           |                                                      |
| comparison            | 对比           | The comparison articles                              |
| Contact Us            | 联系我们       | Also for the menu entry Contact and for Get in touch |
| Cookie Policy         | Cookie 政策    |                                                      |
| copy                  | 复制           |                                                      |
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
| release safety        | 发布安全       |                                                      |
| search                | 搜索           |                                                      |
| services              | 服务           |                                                      |
| shop                  | 商店           |                                                      |
| Star (GitHub)         | Star           | Not translated: 点 Star                              |
| support               | 支持           |                                                      |
| table of contents     | 目录           |                                                      |
| Terms of Service      | 服务条款       |                                                      |
| training              | 培训           |                                                      |
| videos                | 视频           |                                                      |
| YouTube channel       | YouTube 频道   |                                                      |

## Adding a term

Add a row when a term appears for the second time or when two translations of it are in use. Keep the table sorted by the English term within its group, and change existing translations in the same commit.
