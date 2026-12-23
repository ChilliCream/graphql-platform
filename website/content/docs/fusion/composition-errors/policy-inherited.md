---
title: "POLICY_INHERITED"
description: "Composition reports the warning POLICY_INHERITED when a member requires a policy through interface inheritance although no source schema annotated it."
---

A requirement of `@authenticated`, `@requiresScopes` or `@policy` on an interface applies to every implementing type and field, and a requirement on a field applies to the interface field and to the same-named fields of the other implementations. This diagnostic is a warning: composition succeeds and reports it for each member that receives a requirement this way and that no source schema annotated. The message lists each path through which the requirement arrives, separated by a semicolon and a space, and the source schemas that declare it.

# Example

The Search source schema marks `Article.title` with `@authenticated`. `SearchResult.title` and `Video.title` carry no annotation, but both receive the requirement of `Article.title`.

```graphql
# Source schema: Search
type Query {
  search: [SearchResult!]!
}

interface SearchResult {
  title: String
}

type Article implements SearchResult {
  title: String @authenticated
}

type Video implements SearchResult {
  title: String
}
```

Composition reports:

```text
The member 'SearchResult.title' requires a policy through interface inheritance, but no source schema annotated it. The requirement comes from 'Article.title -> SearchResult.title' in the source schemas 'Search'.
The member 'Video.title' requires a policy through interface inheritance, but no source schema annotated it. The requirement comes from 'Article.title -> SearchResult.title -> Video.title' in the source schemas 'Search'.
```

# Fix

Add `@authenticated` to `SearchResult.title` and `Video.title` to make the requirement visible in the source schema. To keep the other members open, remove `@authenticated` from `Article.title` instead.

```graphql
# Source schema: Search
type Query {
  search: [SearchResult!]!
}

interface SearchResult {
  title: String @authenticated
}

type Article implements SearchResult {
  title: String @authenticated
}

type Video implements SearchResult {
  title: String @authenticated
}
```

# Requirement on an interface type

Composition reports the same warning for a type that implements an interface which is annotated, and names the type as the member. Here `SearchResult` is marked with `@authenticated`.

```graphql
# Source schema: Search
type Query {
  search: [SearchResult!]!
}

interface SearchResult @authenticated {
  title: String
}

type Article implements SearchResult {
  title: String
}
```

```text
The member 'Article' requires a policy through interface inheritance, but no source schema annotated it. The requirement comes from 'SearchResult -> Article' in the source schemas 'Search'.
```

Mark `Article` with `@authenticated` as well.

```graphql
# Source schema: Search
type Query {
  search: [SearchResult!]!
}

interface SearchResult @authenticated {
  title: String
}

type Article implements SearchResult @authenticated {
  title: String
}
```

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
