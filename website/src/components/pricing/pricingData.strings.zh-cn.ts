// sourceHash: 7fbbc9655e1911f9
import type source from "./pricingData.strings";

export default {
  free: {
    name: "免费版",
    tagline: "共享云，全托管。",
    features: {
      cloud: "多租户共享云",
      schemas: "包含 schema 和环境",
      operations: "每月 100 万次操作",
      ingest: "每月 2 GB 数据摄取量",
      retention: "日志和追踪保留 3 天",
      support: "社区支持",
    },
    cta: "免费开始使用 Nitro",
  },
  payg: {
    name: "按量付费",
    tagline: "共享云，按用量计费。",
    priceNote: "每月",
    features: {
      cloud: "多租户共享云",
      operations: "包含 500 万次操作，超出部分每 100 万次 $2",
      ingest: "每 100 万次操作含 2 GB 数据摄取量，超出部分每 GB $1.15",
      retention: "日志和追踪保留 60 天",
      support: "邮件支持",
    },
    cta: "免费开始使用 Nitro",
  },
  dedicated: {
    name: "专属版",
    tagline: "单租户，按规模定价。",
    price: "$400 起",
    priceNote: "每月",
    features: {
      cloud: "单租户云或 BYOC",
      pricing: "按实例规格定价",
      retention: "可配置的保留期",
      networking: "私有网络",
      access: "SSO、审计日志和基于角色的访问控制",
    },
    cta: "咨询专属版",
    popularLabel: "专属部署",
  },
  self: {
    name: "自托管版",
    tagline: "运行在你的基础设施上。",
    price: "定制报价",
    features: {
      infrastructure: "在你自己的基础设施上运行",
      airGapped: "支持物理隔离环境和本地部署",
      retention: "可配置的保留期",
      support: "优先工程支持",
      releases: "长期发布通道",
    },
    cta: "咨询自托管版",
  },
} satisfies typeof source;
