// sourceHash: 9f6a18299b4303a0
import type source from "./Search.strings";

export default {
  label: "搜索",
  unavailable: "搜索不可用：尚未配置 Algolia 凭据",
  placeholder: "搜索文档和博客…",
  unanswered: "搜索服务没有响应，请检查你的网络连接。未能搜索",
  modal: {
    searchBox: {
      clearButtonTitle: "清除",
      clearButtonAriaLabel: "清除查询",
      closeButtonText: "关闭",
      closeButtonAriaLabel: "关闭",
      searchInputLabel: "搜索",
    },
    footer: {
      selectText: "选择",
      selectKeyAriaLabel: "回车键",
      navigateText: "切换",
      navigateUpKeyAriaLabel: "向上箭头",
      navigateDownKeyAriaLabel: "向下箭头",
      closeText: "关闭",
      closeKeyAriaLabel: "Esc 键",
      poweredByText: "搜索提供者",
    },
    startScreen: {
      recentSearchesTitle: "最近查看的文档",
      saveRecentSearchButtonTitle: "固定此搜索",
      removeRecentSearchButtonTitle: "从历史记录中移除此搜索",
      favoriteSearchesTitle: "已固定",
      removeFavoriteSearchButtonTitle: "移除此已保存的搜索",
    },
    errorScreen: {
      titleText: "无法获取结果",
      helpText: "请检查你的网络连接。",
    },
    noResultsScreen: {
      noResultsText: "没有找到相关结果",
      suggestedQueryText: "你可以尝试搜索",
      reportMissingResultsText: "你认为这个查询应该有结果？",
      reportMissingResultsLinkText: "告诉我们。",
    },
  },
} satisfies typeof source;
