// sourceHash: 831aa17578e412e6
import type source from "./PipelineChoiceTabs.strings";

export default {
  gitHubActions: "GitHub Actions",
  azureDevOps: "Azure DevOps",
  cli: "CLI",
  azureDevOpsNote:
    "使用这些任务之前，请先在你的 Azure DevOps 组织中安装 <extension>Nitro Azure Pipelines Tasks</extension> 扩展，然后按照<guide>身份验证指南</guide>配置身份验证。",
} satisfies typeof source;
