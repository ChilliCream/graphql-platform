// sourceHash: 54bc9f3d49ea4d9c
import type source from "./UnlockBand.strings";

export default {
  title: "随着用量增长解锁更多",
  description:
    "承诺每月最低消费，即可解锁与你的消费额相应的更多支持和部署选项。",
  unlocks: {
    business: {
      spend: "$2,000 / 月",
      title: "商业级支持",
      description: "更快的响应时间，以及指定的支持联系人。",
    },
    enterprise: {
      spend: "$4,000 / 月",
      title: "企业级支持",
      description: "优先的工程支持，以及专属的解决方案架构师。",
    },
    byoc: {
      spend: "$6,000 / 月",
      title: "BYOC",
      description: "自带云，在你自己的账号中运行 Nitro。",
    },
  },
} satisfies typeof source;
