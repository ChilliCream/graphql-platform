export default {
  label: "Search",
  unavailable: "Search is unavailable — Algolia credentials are not configured",
  placeholder: "Search docs and blog...",
  unanswered:
    "Search did not answer. Check your network connection. No results for",
  modal: {
    searchBox: {
      clearButtonTitle: "Clear",
      clearButtonAriaLabel: "Clear the query",
      closeButtonText: "Close",
      closeButtonAriaLabel: "Close",
      searchInputLabel: "Search",
    },
    footer: {
      selectText: "Select",
      selectKeyAriaLabel: "Enter key",
      navigateText: "Navigate",
      navigateUpKeyAriaLabel: "Arrow up",
      navigateDownKeyAriaLabel: "Arrow down",
      closeText: "Close",
      closeKeyAriaLabel: "Escape key",
      poweredByText: "Powered by",
    },
    startScreen: {
      recentSearchesTitle: "Recently viewed docs",
      saveRecentSearchButtonTitle: "Pin this search",
      removeRecentSearchButtonTitle: "Remove this search from history",
      favoriteSearchesTitle: "Pinned",
      removeFavoriteSearchButtonTitle: "Remove this saved search",
    },
    errorScreen: {
      titleText: "Unable to fetch results",
      helpText: "You might want to check your network connection.",
    },
    noResultsScreen: {
      noResultsText: "No results found for",
      suggestedQueryText: "Try searching for",
      reportMissingResultsText: "Believe this query should return results?",
      reportMissingResultsLinkText: "Let us know.",
    },
  },
};
