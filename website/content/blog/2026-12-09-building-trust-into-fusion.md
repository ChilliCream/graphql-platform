---
date: "2026-12-09"
title: "Building Trust into Fusion"
description: "Fusion 16.8 adds @authenticated, @requiresScopes, @policy, and execution-gated authorization auditing across GraphQL Federation and Apollo Federation."
tags:
  [
    "fusion",
    "graphql",
    "federation",
    "apollo-federation",
    "authorization",
    "dotnet",
  ]
category: "Release"
featuredImage: "header.png"
author: Michael Staib
authorUrl: https://github.com/michaelstaib
authorImageUrl: https://avatars1.githubusercontent.com/u/9714350?s=100&v=4
---

One of the fundamental ideas behind GraphQL Federation is to give individual teams ownership over their respective domains while providing clients with a unified API.

But domain ownership goes beyond deciding which types and fields a team contributes to the graph. It also means being able to define who is allowed to access the data exposed through those types and fields.

In a federated architecture, we want individual teams to be able to express their authorization requirements as part of their schemas while having a consistent mechanism for enforcing those requirements across the entire graph.

With Fusion 16.8, we are evolving our authorization model by introducing support for the `@authenticated`, `@requiresScopes`, and `@policy` directives.

However, with this release, we wanted to go beyond simply enforcing authorization policies. We also wanted to address a particularly important challenge in regulated environments: being able to demonstrate why access to sensitive data was granted or denied.

The foundation for all of this is the GraphQL schema itself.

# Authorization as Part of the Schema

Traditionally, we have used the `@authorize` directive to express authorization requirements in both Hot Chocolate and Fusion.

One of our goals with Fusion is to make it as easy as possible for organizations with existing federated GraphQL architectures to adopt Fusion without having to make changes to their subgraphs. An important part of this is ensuring that existing authorization requirements expressed in their schemas continue to work with Fusion.

With Fusion 16.8, we are therefore aligning our authorization model with Apollo Federation, replacing the `@authorize` directive in our federated schemas with three dedicated directives: `@authenticated`, `@requiresScopes`, and `@policy`.

This allows organizations already using Apollo Federation to move to Fusion without having to change how they express authorization requirements in their subgraph schemas.

At the same time, by separating authentication, scope-based authorization, and policy-based authorization into distinct directives, we get a more expressive authorization model that makes the security requirements of our data explicit.

All three directives are supported across both the open GraphQL Federation specification and Apollo Federation, allowing us to provide a consistent authorization model even in federated architectures that combine subgraphs from both federation flavors.

## Authentication

The simplest of these directives is `@authenticated`. It allows us to express that a field or type can only be accessed by an authenticated user.

```sdl
type Query {
  products: [Product!]!
  me: User @authenticated
}
```

In this example, anyone can query the list of products, but only authenticated users can access the `me` field.

We can also apply the directive at the type level.

```sdl
type User @authenticated {
  id: ID!
  name: String!
  email: String!
}
```

By annotating the `User` type with `@authenticated`, we require authentication regardless of where in the graph the user is being accessed.

## Scope-Based Authorization

While authentication tells us who is accessing our graph, we often need more granular control over what they are allowed to access.

The `@requiresScopes` directive allows us to express authorization requirements based on the scopes granted to the caller.

```sdl
type User {
  id: ID!
  name: String!
  email: String
    @requiresScopes(scopes: [["user:read:email"]])
}
```

In this example, accessing the `email` field requires the `user:read:email` scope.

What makes `@requiresScopes` particularly flexible is that it allows us to express combinations of scopes using AND and OR semantics.

```sdl
type User {
  id: ID!
  name: String!
  email: String
    @requiresScopes(
      scopes: [
        ["user:read", "user:read:email"]
        ["admin"]
      ]
    )
}
```

The caller must either have both the `user:read` and `user:read:email` scopes or have the `admin` scope.

The scopes within an inner list are combined using AND semantics, while the outer list uses OR semantics.

This allows us to express fairly sophisticated authorization requirements directly in our GraphQL schema.

## Policy-Based Authorization

While scopes are a great way to express permissions, authorization requirements are not always as simple as checking whether an access token contains a particular scope.

Imagine, for instance, an application that exposes employee information. Whether someone is allowed to access sensitive information might depend on their role, their department, or even the purpose for which they are accessing the information.

Trying to express all these rules through scopes alone can quickly become impractical.

This is where `@policy` comes in.

```sdl
type Employee {
  id: ID!
  name: String!
  department: String!
  salary: Float
    @policy(policies: [["CanViewSalary"]])
}
```

Instead of describing how authorization works in the schema, we reference a named authorization policy.

The actual authorization logic is implemented outside the schema and evaluated by the gateway.

This allows us to evolve our authorization policies independently of the GraphQL schema while still making the authorization requirements of individual fields explicit.

Just like `@requiresScopes`, the `@policy` directive allows us to combine multiple policies using AND and OR semantics.

```sdl
type Employee {
  id: ID!
  name: String!
  department: String!
  salary: Float
    @policy(
      policies: [
        ["IsHR", "CanViewSalary"]
        ["IsAdministrator"]
      ]
    )
}
```

In this example, the caller must either satisfy both the `IsHR` and `CanViewSalary` policies or satisfy the `IsAdministrator` policy.

What is great about this approach is that the schema describes the authorization requirements of the data without being concerned with how those requirements are evaluated.

# Authorization in a Federated Architecture

What makes these directives particularly powerful in a federated architecture is that individual subgraphs can declare their own authorization requirements alongside the types and fields they contribute to the graph.

Imagine an organization where one team owns customer information, another team owns financial transactions, and yet another team owns employee information.

Each of these teams has different authorization requirements for the data they expose.

Rather than maintaining a separate authorization configuration at the gateway that needs to be kept in sync with the schemas of all these services, each team can declare the authorization requirements for its own domain directly in its source schema.

During composition, these authorization requirements are incorporated into the composite schema, allowing Fusion to enforce them centrally at the gateway.

This gives individual teams ownership over the authorization requirements of their respective domains while providing a consistent mechanism for enforcing those requirements across the entire graph.

# Beyond Authorization

In many applications, it is sufficient to evaluate an authorization policy and either grant or deny access to the requested data.

However, in regulated environments, authorization is often only part of the story.

Imagine a financial institution that exposes sensitive customer information through a federated GraphQL API.

It is not necessarily enough to know that an employee was authorized to access a customer's financial information. We may also need to be able to demonstrate why that employee was authorized to access that information.

Which policy permitted access? What information was used to arrive at that decision? Under what circumstances was access granted?

And can we demonstrate that the authorization decision was recorded before the protected data was accessed?

This is where authorization auditing becomes particularly interesting.

# Making Auditing Part of the Execution Engine

With Fusion 16.8, we are introducing authorization auditing capabilities that allow us to record authorization decisions as part of the execution of a GraphQL request.

With an audit provider configured, Fusion records policy decisions, including the outcome of the evaluation, and can capture the reasons behind those decisions as well as additional structured data.

However, what makes this particularly interesting is how we have integrated auditing into the execution engine itself.

Rather than treating auditing as a side effect of authorization, Fusion makes recording the authorization decision a prerequisite for fetching protected data from a subgraph.

Before Fusion issues a request to a subgraph to fetch protected data, it ensures that the corresponding audit record has been committed.

This is an important distinction.

If we treat auditing as a side effect of request execution, there is potentially a window in which protected data has already been fetched but the authorization decision has not yet been recorded.

If something goes wrong during that time, we may end up having accessed sensitive information without a corresponding audit record.

By making the committed audit record a prerequisite for fetching protected data, we eliminate this window within the execution flow.

This provides a much stronger guarantee than retrospectively logging authorization decisions or only reporting which fields were filtered out of a GraphQL response.

# From Authorization to Accountability

We are making accountability an integral part of the federated architecture where individual teams can declare the authorization requirements of their data directly in their source schemas. These requirements become part of the composite schema and are enforced centrally by the gateway.

At the same time, the gateway can ensure that authorization decisions are recorded before protected data is fetched.

Rather than having individual services implement their own mechanisms for authorization auditing, we can provide a consistent approach across the entire federated graph.

This becomes particularly important in industries such as banking, insurance, and healthcare, where being able to demonstrate why access to sensitive data was granted can be just as important as enforcing the authorization requirements themselves.

# Supporting Both Federation Specifications

As with the new [contextual field dependencies](https://chillicream.com/blog/2026-12-08-putting-graphql-federation-into-context) we introduced in Fusion 16.8, our new authorization capabilities are also available across both the open GraphQL Federation specification and Apollo Federation.

You can mix and match subgraphs from both federation flavors within a single project while benefiting from a consistent authorization and auditing mechanism across your entire graph.

# What's Next

While the authorization and auditing capabilities we are introducing with Fusion 16.8 are an important step forward, there is a lot more we want to do in this area.

With version 17, we are building on these foundations by introducing Open Policy Agent (OPA) integration and with Nitro you get your integrated authorization auditing cockpit which gives you easy visibility into authorization decisions.

However, we want to go beyond policies that simply determine whether access to a particular piece of information should be granted or denied. This is why we are introducing data masking capabilities that allow us to selectively hide or obfuscate sensitive information based on authorization policies.

This becomes particularly interesting as AI agents increasingly interact with our APIs on behalf of users.

Just because a user is authorized to access a particular piece of information does not necessarily mean that an agent acting on behalf of that user should have access to the same information.

By combining policy-based authorization, data masking, and authorization auditing, we can not only control what data is exposed to individual agents but also establish an audit trail of what data they were authorized to access, on whose behalf, why, and under what conditions.

But that is a topic for another article.
