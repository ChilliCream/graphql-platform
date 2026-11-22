// sourceHash: 79b8c1c4807e981a
import type source from "./PricingFaq.strings";

export default {
  eyebrow: "FAQ",
  heading: "常见问题",
  items: {
    free: {
      question: "Nitro 免费版包含哪些内容？",
      answer:
        "免费版运行在共享云上，包含 schema 和环境、每月 100 万次操作和 2 GB 数据摄取量，以及 3 天的日志和追踪保留期，每月费用为 0 美元。",
    },
    payg: {
      question: "按量付费如何计价？",
      answer:
        "按量付费每月 20 美元，包含 500 万次操作、每 100 万次操作 2 GB 的数据摄取量，以及 60 天的保留期。超出部分按每 100 万次操作 2 美元、每 GB 数据摄取量 1.15 美元计费。",
    },
    dedicated: {
      question: "Nitro 专属实例如何定价？",
      answer:
        "专属版每月 400 美元起，按实例规格和用量规模定价。它支持 ChilliCream 云上的单租户部署或 BYOC，并提供可配置的保留期和私有网络。",
    },
    self: {
      question: "什么情况下应该选择自托管版 Nitro？",
      answer:
        "当 Nitro 必须运行在你自己的基础设施上（包括本地环境或物理隔离环境）时，选择自托管版。该方案采用定制报价，提供可配置的保留期、长期发布通道和优先工程支持。",
    },
    access: {
      question: "哪些方案包含 SSO 和审计日志？",
      answer:
        "专属版和自托管版包含 SSO、审计日志，以及带有按阶段划分的发布权限的角色。在目前的对比中，免费版和按量付费不包含这些访问控制功能。",
    },
    choosing: {
      question: "如何在专属版、BYOC 和自托管版之间选择？",
      answer:
        "需要由 ChilliCream 云托管的单租户部署时，选择专属版；要在你自己的云账号中运行专属实例时，选择 BYOC；要在你自己的基础设施上运行 Nitro 时，选择自托管版。联系我们，一起评估隔离、网络、保留期和数据位置方面的要求。",
    },
  },
} satisfies typeof source;
