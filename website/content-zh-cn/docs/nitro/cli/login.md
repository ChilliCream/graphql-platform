---
title: "login 命令"
description: "使用 `nitro login` 以交互方式完成 Nitro CLI 的身份验证：通过浏览器登录，选择默认工作区，并将会话保存在本地。"
sourceHash: "5c380951166bd23c"
---

`nitro login` 命令会通过默认浏览器以交互方式完成登录。身份验证完成后，CLI 会提示你选择默认工作区（只有一个工作区时会跳过这一步），并将会话保存在本地，这样后续命令就不再需要 `--api-key`。

对于 CI/CD 等非交互式环境，请完全跳过 `nitro login`，改为在每次调用时使用 `--api-key` 进行身份验证（参阅[全局选项](./global-options.md)）。

```shell
nitro login
```

# 参数 {/* #arguments */}

| 参数    | 说明                                                 |
| ------- | ---------------------------------------------------- |
| `<url>` | Nitro 后端的 URL。仅在自托管或专属部署时才需要指定。 |

# 示例 {/* #examples */}

登录默认的 Nitro Cloud：

```shell
nitro login
```

使用位置参数登录自托管或专属部署：

```shell
nitro login "<nitro-backend-url>"
```
