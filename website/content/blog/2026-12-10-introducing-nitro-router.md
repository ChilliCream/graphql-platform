---
date: "2026-12-10"
title: "Introducing Nitro Router"
description: "Nitro Router is a single-binary Native AOT GraphQL Federation router built on Fusion, with embedded OPA policies, authorization auditing, and Nitro integration."
tags: ["nitro", "fusion", "graphql", "federation", "apollo-federation", "opa"]
category: "Release"
featuredImage: "header.png"
author: Michael Staib
authorUrl: https://github.com/michaelstaib
authorImageUrl: https://avatars1.githubusercontent.com/u/9714350?s=100&v=4
---

<!-- cspell:words rearchitect Regorus Rego Wasm -->

Over the last two years, we have invested heavily in rebuilding the foundations of our GraphQL platform.

Much of this effort has gone into Fusion, our GraphQL Federation gateway, where we have built a new execution engine, a new GraphQL type system, and a highly optimized architecture that allows us to compete with the fastest and most memory-efficient gateways on the market.

But performance was never our only goal.

We also wanted to build a gateway that embraces the entire GraphQL Federation ecosystem, regardless of which technologies are used to implement the individual subgraphs or which federation specification they adhere to.

With Platform 17, we are taking the next step in this journey by introducing a new product: Nitro Router.

# A New Generation of GraphQL Routers

Nitro Router is a high-performance, single-binary GraphQL Federation router built on top of the Fusion core architecture.

It builds on everything we have achieved with Fusion over the last two years, combining its performance, memory efficiency, and federation capabilities with advanced security, observability, and governance capabilities.

With Nitro Router, our goal is to provide an out-of-the-box solution for running and managing federated GraphQL architectures at scale.

Rather than having to build and maintain your own gateway application, you can deploy Nitro Router as a standalone executable and configure it to meet the requirements of your infrastructure.

And because Nitro Router is compiled to native code using Native AOT, it benefits from the same performance characteristics and low memory footprint that we have worked so hard to achieve with Fusion.

# Bringing the GraphQL Federation Ecosystem Together

One of our fundamental goals with Fusion has been interoperability.

We do not believe that adopting a GraphQL Federation gateway should require organizations to rewrite their subgraphs, change their technology stack, or commit to a particular vendor's ecosystem.

Fusion already supports both the open GraphQL Federation specification and Apollo Federation, allowing organizations to mix and match subgraphs from both federation flavors within a single project.

With Nitro Router, we are taking interoperability a step further.

In addition to supporting both federation specifications, Nitro Router will support Apollo's Connector specification and the Apollo Supergraph format.

This means that organizations with existing Apollo Federation architectures will be able to adopt Nitro Router without having to rearchitect their federated graph or rewrite their subgraph schemas.

You should be able to take your existing federated graph and run it with Nitro Router, regardless of which federation specification you are building on.

At the same time, you have the freedom to gradually adopt the open GraphQL Federation specification at your own pace, one subgraph at a time.

# Built on a High-Performance Foundation

With Fusion 16.8, we have reached a number of important milestones in terms of performance and memory efficiency. Nitro Router builds on this same core architecture, and even our early Nitro Router previews are already outperforming Fusion 16.8 in some of our benchmarks. You can read more about our performance journey in [Breaking the Performance Barrier](./2026-12-07-fusion-16-8.md) and follow our ongoing progress on our [GraphQL Federation benchmarks page](/benchmarks/graphql-federation).

# Extensibility

One of the challenges when building a router that is compiled to native code is extensibility. With Native AOT, we can no longer dynamically load .NET assemblies at runtime, so we needed a different approach.

With Nitro Router, we are embracing WebAssembly (Wasm) as our extensibility model. By embedding a WebAssembly runtime directly into the router, we provide a high-performance plugin system that allows developers to extend the router using the programming language of their choice, whether that is Rust, Go, C++, C#, Java, JavaScript, TypeScript, or any other language that targets WebAssembly.

Plugins can hook directly into different stages of the request lifecycle, with the plugin architecture designed to keep overhead on the execution path to a minimum. Each plugin runs in a sandboxed WebAssembly environment, isolating custom functionality from the router core.

This gives us the benefits of a single-binary, natively compiled router without sacrificing extensibility or tying developers to a particular programming language or ecosystem.

# Security and Governance

Running a federated GraphQL architecture at scale is about much more than efficiently routing requests to subgraphs.

Organizations also need to be able to control who has access to their data, enforce authorization policies consistently across their graph, and demonstrate why access to sensitive information was granted or denied.

With Fusion 16.8, we have already laid much of the foundation for this by introducing a more expressive authorization model and making authorization auditing an integral part of the execution engine.

With Nitro Router, we are building on these foundations.

## Open Policy Agent

Nitro Router introduces native integration with [Open Policy Agent](https://www.openpolicyagent.org/) (OPA), allowing organizations to express sophisticated authorization policies independently of their GraphQL schemas.

Individual teams can declare the authorization requirements of their data directly in their subgraph schemas, while the actual authorization logic can be managed centrally through OPA policies.

However, when we designed the OPA integration for Nitro Router, we wanted to avoid introducing additional latency into the execution path.

Rather than relying on a separate OPA sidecar, we have integrated Microsoft's [Regorus](https://github.com/microsoft/regorus), a high-performance Rego policy engine written in Rust, directly into the Nitro Router core.

This allows us to evaluate authorization policies in-process, without the communication and serialization overhead associated with calling a separate policy engine. Policy evaluation becomes an integral part of the router's execution engine rather than an external service it needs to communicate with.

The Nitro control plane acts as an OPA-compatible bundle service, allowing Nitro Router instances to retrieve their policies directly from Nitro. This enables organizations to centrally manage and distribute authorization policies across their entire router infrastructure while keeping policy evaluation local to each router.

Authorization policies can therefore evolve independently of both the subgraph schemas and the router deployments.

What we get is the flexibility of a standardized policy language, the operational benefits of centralized policy management, and the performance characteristics of an embedded policy engine.

## Authorization Auditing

However, as authorization policies evolve independently of our applications, it becomes increasingly important to understand not only which authorization decisions were made but also which policies were in effect at the time those decisions were made.

Nitro Router builds on the authorization auditing capabilities introduced with Fusion 16.8, where committing an authorization audit record becomes a prerequisite for fetching protected data from a subgraph.

Through its integration with Nitro, organizations gain visibility into which authorization policies were evaluated, whether access was granted or denied, the reasons behind those decisions, and the exact version of each policy used to make those decisions.

This allows organizations to trace historical authorization decisions back to the policies that were in effect at the time, even as those policies continue to evolve.

This is particularly important in regulated industries such as banking, insurance, and healthcare, where organizations may need to demonstrate why access to sensitive information was granted months or even years after the authorization decision was made.

By bringing policy management, policy distribution, policy evaluation, and authorization auditing together, we are making accountability an integral part of the federated architecture rather than something that needs to be implemented separately by individual services.

## Beyond Granting and Denying Access

Traditionally, authorization policies have been concerned with answering a relatively simple question: is the caller allowed to access a particular piece of data?

However, there are many scenarios where the answer is not simply yes or no.

Sometimes, we want to provide access to information while masking certain aspects of that information, depending on who is accessing it and under what circumstances.

With Nitro Router, we are extending our policy-based authorization capabilities to support data masking.

This allows organizations to provide access to the information necessary to accomplish a particular task while protecting sensitive information that is not required for that task.

This becomes particularly interesting as AI agents increasingly interact with our APIs on behalf of users.

Just because a user is authorized to access a particular piece of information does not necessarily mean that an agent acting on behalf of that user should have access to the same information.

We will explore this topic in more detail in a separate article.

# A Router and a Control Plane

One of the things that makes Nitro Router particularly interesting is its integration with Nitro.

For years, Nitro has been at the heart of our enterprise offering, providing capabilities for schema management, API analytics, observability, and governance.

With Platform 17, we are introducing a completely revamped Nitro Portal that brings these capabilities together in a new user experience.

The combination of Nitro Router and the Nitro Portal allows organizations to go beyond simply operating a GraphQL Federation gateway.

It provides a unified platform for managing their federated GraphQL architecture, understanding how their APIs are being used, monitoring their infrastructure, and enforcing governance requirements.

The router is responsible for executing requests efficiently and securely, while Nitro provides the visibility and control needed to operate and evolve the graph.

Together, they form the foundation of our next-generation GraphQL Federation platform.

# Looking Ahead

With Nitro Router, we are bringing together much of what we have been working on over the last two years.

Performance, interoperability, security, observability, and governance are not isolated features. They are fundamental aspects of operating a federated GraphQL architecture in production.

Our goal is to bring these capabilities together in a product that is easy to deploy, efficient to operate, and flexible enough to integrate into existing enterprise architectures.

And we are only getting started.

# Early Access

We have already started releasing early versions of Nitro Router and are looking forward to working with organizations interested in exploring these new capabilities.

If you are interested in evaluating Nitro Router within your existing GraphQL Federation architecture, reach out to our team for early access.

Both Nitro Router and the new Nitro Portal are scheduled for release in late January 2027.
