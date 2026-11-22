---
title: "工作区"
description: "工作区用于在 Nitro 组织内对 API、文档和环境进行分组；可以在状态栏中切换工作区，也可以使用 nitro workspace create 创建工作区。"
sourceHash: "6d617719e8e3954e"
---

工作区是组织内的逻辑分组。一个工作区可以代表一个团队、一个部门，或一组彼此相关的 API。

每个工作区都有自己的 API、文档、API 文档、环境等资源。资源不能在工作区之间共享。

默认情况下，组织的所有成员都可以访问所有工作区，并编辑其中的文档。今后我们会为工作区提供更细粒度的权限。

在 Nitro 中，可以通过状态栏切换工作区。

![状态栏中的工作区和组织切换器截图](../../../public/images/nitro-docs/workspace-0.webp)

目前只能通过 Nitro CLI 创建工作区。要创建新的工作区，请使用 `nitro workspace create` 命令。
有关 Nitro CLI 的更多信息，请参阅[此处](./cli/installation.md)。
