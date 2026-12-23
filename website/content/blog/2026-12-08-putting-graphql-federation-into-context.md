---
date: "2026-12-08"
title: "Putting GraphQL Federation into Context"
description: "Fusion 16.8 introduces contextual field dependencies with @context and @require across both the open GraphQL Federation specification and Apollo Federation."
tags: ["fusion", "graphql", "federation", "apollo-federation", "dotnet"]
category: "Release"
featuredImage: "header.png"
author: Michael Staib
authorUrl: https://github.com/michaelstaib
authorImageUrl: https://avatars1.githubusercontent.com/u/9714350?s=100&v=4
---

One of the fundamental building blocks of GraphQL Federation is the ability to express dependencies between fields across subgraphs.

These dependencies allow us to distribute our GraphQL schema across multiple services while letting the gateway figure out how to bring the data together. Individual services can focus on their own domain without having to know how the entire graph is put together.

However, there are scenarios where resolving a field requires more than just information about the object itself. Sometimes, we need information about the context in which that object is being accessed.

With Fusion 16.8, we are introducing support for contextual field dependencies across both the open GraphQL Federation specification and Apollo Federation.

Let's take a closer look at what contexts are, why we need them, and how they work.

# Beyond Traditional Field Dependencies

Imagine that we are building a financial application where users can access their transactions through a federated GraphQL API.

A user has a preferred currency, and when accessing their transactions, we want the transaction amounts to be expressed in that currency.

From a client's perspective, we want to be able to issue a query like this:

```graphql
query {
  me {
    transactions {
      id
      amount
    }
  }
}
```

The client should not have to know the user's preferred currency or explicitly pass it along to each transaction.

Traditionally, with the `@require` directive in GraphQL Federation, we could express dependencies on other fields of the transaction, even if those fields were provided by other subgraphs.

However, the preferred currency is not a property of the transaction itself. It is a property of the user through which we are accessing the transaction.

What we need is a way to express a dependency on an object further up the query.

This is where `@context` comes in.

# Establishing a Context

The `@context` directive is a new feature currently being [proposed for the GraphQL Federation specification](https://github.com/graphql/graphql-federation-spec/pull/241).

If you are familiar with Apollo Federation, you might already know this concept from its `@context` and `@fromContext` directives.

Let's take a look at the following source schema:

```sdl
type Query {
  me: User
  transactionById(id: ID!): Transaction @lookup
}

type User @key(fields: "id") @context(name: "user") {
  id: ID!
  preferredCurrency: Currency!
  transactions: [Transaction!]!
}

type Currency {
  isoCode: String!
}

type Transaction @key(fields: "id") {
  id: ID!
  amount(
    currency: String!
      @require(field: "$user.preferredCurrency.isoCode")
  ): Int!
}
```

By annotating the `User` type with `@context(name: "user")`, we establish a named context that makes the data of a user available to fields resolved further down the query.

The `Transaction` type can now express a dependency on the user's preferred currency through the `@require` directive.

The expression `$user.preferredCurrency.isoCode` tells Fusion that the currency argument of the `amount` field must be populated from the nearest object further up the query that establishes the `user` context.

What is particularly interesting about this approach is that the transaction resolver does not need to know anything about the user or how to fetch the user's preferred currency.

It simply declares that it needs a currency to resolve the amount.

Fusion takes care of the rest.

# Keeping the Client API Simple

From a client's perspective, the `Transaction` type in the composite schema simply looks like this:

```sdl
type Transaction {
  id: ID!
  amount: Int!
}
```

The currency argument is an implementation detail of the source schema and is not exposed to the client.

The client can therefore issue the same simple query we looked at earlier:

```graphql
query {
  me {
    transactions {
      id
      amount
    }
  }
}
```

Fusion takes care of fetching the user's preferred currency and passing it to the `amount` field resolver for each transaction.

The client does not need to understand the dependencies between the different fields, which subgraphs provide them, or how the data needs to flow between those subgraphs.

This is one of the things I particularly like about GraphQL Federation. We can introduce sophisticated execution behavior into our graph without increasing the complexity of the API that we expose to our clients.

# Contexts Are Scoped to the Execution Path

One important aspect of contexts is that they are not global to a GraphQL request. Instead, contexts are scoped to the path through which we reach an object.

Imagine, for instance, an e-commerce application where the price of a product depends on the customer accessing it. A regular customer might pay the full price, while a premium customer receives a discount.

Let's assume that the `User` type establishes a context and that the `price` field on the `Product` type has a contextual dependency on the user's customer tier.

Now consider the following query:

```graphql
query {
  users {
    name
    customerTier
    recommendedProducts {
      id
      name
      price
    }
  }
}
```

Both users might have the same product in their recommendations, but depending on their customer tier, the price of that product might be different.

The response could look like this:

```json
{
  "data": {
    "users": [
      {
        "name": "Alice",
        "customerTier": "REGULAR",
        "recommendedProducts": [
          {
            "id": "123",
            "name": "Coffee Machine",
            "price": 299
          }
        ]
      },
      {
        "name": "Bob",
        "customerTier": "PREMIUM",
        "recommendedProducts": [
          {
            "id": "123",
            "name": "Coffee Machine",
            "price": 249
          }
        ]
      }
    ]
  }
}
```

Notice that we are accessing the exact same product, with the same entity ID, twice within a single GraphQL request. Yet, the `price` field resolves to a different value depending on the path through which we reach the product.

When Fusion resolves the price for Alice, it passes along Alice's customer tier. When it resolves the price for Bob, it passes along Bob's customer tier.

The product subgraph does not need to know how we reached the product or even which user we are accessing it through. It simply receives the customer tier as an argument to its price resolver.

This is what makes contextual field dependencies so powerful. We can express dependencies not only on the data of an object itself but also on the context in which that object is being accessed, without exposing these dependencies as arguments in our client-facing API.

While this example illustrates how contextual field dependencies work, it also highlights an important consideration when designing our GraphQL schemas.

Many GraphQL clients use a normalized cache in which entities are identified by their type and ID. In our example, the same product suddenly has two different prices depending on the context in which it is accessed. From the perspective of a normalized client cache, however, both products represent the same entity. This means that one price could overwrite the other in the client store.

To make this work with standard entity normalization, we would need to distinguish the contextual representations of the product, for instance, by giving them different IDs. However, changing the identity of an entity can have a ripple effect throughout our system. Alternatively, we could model the contextual price separately from the product itself.

This is why we need to be deliberate about how and when we use contextual field dependencies.

In practice, many use cases for contextual field dependencies are more controlled and predictable. The context might be stable within the lifetime of a client cache, or the contextual data might belong to an object whose identity already reflects that context.

Contextual field dependencies give us a powerful new tool for expressing relationships within our graph, but they do not relieve us of the responsibility of designing a consistent and predictable client-facing API.

# A Unified Approach to Field Dependencies

Unlike Apollo Federation, which introduces a separate `@fromContext` directive to consume contextual data, the proposal for the open GraphQL Federation specification extends the existing `@require` directive with support for context paths.

This becomes particularly interesting when we need to combine information from the object itself with information from its surrounding context.

Let's extend our transaction example a little.

Imagine that converting a transaction amount requires both the user's preferred currency and an exchange rate associated with the transaction.

```sdl
type Transaction @key(fields: "id") {
  id: ID!
  exchange: Exchange!
  amount(
    conversion: ConversionInput!
      @require(
        field: """
        {
          currency: $user.preferredCurrency.isoCode
          rate: exchange.rate
        }
        """
      )
  ): Int!
}

type Exchange {
  rate: Float!
}

input ConversionInput {
  currency: String!
  rate: Float!
}
```

Here, we are expressing two different kinds of dependencies within a single `@require` directive.

The currency is taken from the user context, while the exchange rate is taken from the transaction itself.

Fusion brings these two pieces of information together and supplies them as a single input object to the field resolver.

Since context paths are an extension of the existing field selection map syntax, we can combine contextual dependencies with traditional field dependencies without introducing a separate mechanism for each.

From the perspective of the field resolver, it does not matter where the data comes from.

It receives the information it needs to perform its work, while Fusion takes care of figuring out how to obtain that information.

By extending `@require` rather than introducing a separate directive for consuming contextual data, we get a unified mechanism for expressing field dependencies, regardless of whether the data comes from the object itself or from its surrounding context.

# Supporting Both Federation Specifications

One of our goals with Fusion is to give developers the freedom to choose how they build their federated GraphQL APIs.

Fusion supports both the open GraphQL Federation specification and Apollo Federation. You can even mix and match subgraphs from both federation flavors within a single project.

With 16.8, we have introduced support for both the proposed contextual field dependencies in the open GraphQL Federation specification and Apollo Federation's existing `@context` and `@fromContext` directives.

If you already have Apollo Federation subgraphs that make use of contexts, you can continue using them with Fusion without having to rewrite your source schemas.

At the same time, developers adopting the open GraphQL Federation specification can take advantage of contextual field dependencies through the existing `@require` directive.

Regardless of which federation flavor your subgraphs use, Fusion takes care of propagating the contextual data through the execution engine.

# Looking Ahead

What I find particularly exciting about contexts is that they further extend what we can express declaratively in a federated GraphQL schema.

Instead of having to implement additional orchestration logic in our services, we can define contextual dependencies directly in the schema.

During composition, we validate that these dependencies can be satisfied across the federated graph, allowing us to catch invalid or unresolvable dependencies at build time rather than discovering them at runtime.

This is one of the fundamental strengths of GraphQL Federation. We are not simply moving orchestration logic from our services into the gateway. We are turning implicit runtime dependencies into explicit, statically validated schema contracts.

This allows individual services to remain focused on their own domain while the federation layer takes care of coordinating the flow of data across the graph.

Contextual field dependencies are available today with Fusion 16.8.

If you are interested in the evolution of this feature within the open GraphQL Federation specification, you can follow the [proposal on GitHub](https://github.com/graphql/graphql-federation-spec/pull/241) and participate in the discussion.

As always, we are interested in hearing how you are using these capabilities in your federated GraphQL architectures.
