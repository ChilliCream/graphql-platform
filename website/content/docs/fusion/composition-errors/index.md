---
title: "Composition Errors"
description: "Every diagnostic that Fusion composition reports, with an example and the fix for each."
---

Composition reports each problem it finds in the source schemas as a diagnostic. A diagnostic has a message that names the affected type, field or source schema, and a stable code such as `INVALID_FIELD_SHARING`.

Every code has a page with an example that produces the diagnostic, the fix for the example, and links to the concept behind it.

| Code                                                                              | Severity | Description                                                                                        |
| --------------------------------------------------------------------------------- | -------- | -------------------------------------------------------------------------------------------------- |
| [ENUM_VALUES_MISMATCH](./enum-values-mismatch.md)                                 | Error    | An enum type does not define the same values in every source schema that defines it.               |
| [FIELD_ARGUMENT_NOT_SHARED](./field-argument-not-shared.md)                       | Warning  | An optional argument of a field is not defined in every source schema that defines the field.      |
| [FIELD_ARGUMENT_TYPES_NOT_MERGEABLE](./field-argument-types-not-mergeable.md)     | Error    | An argument of a field has a different type in two source schemas.                                 |
| [FIELD_WITH_MISSING_REQUIRED_ARGUMENT](./field-with-missing-required-argument.md) | Error    | A source schema does not define an argument that another source schema requires on the same field. |
| [INPUT_FIELD_DEFAULT_MISMATCH](./input-field-default-mismatch.md)                 | Error    | An input field has different default values in two source schemas.                                 |
| [INPUT_FIELD_NOT_SHARED](./input-field-not-shared.md)                             | Warning  | An optional input field is not defined in every source schema that defines the input type.         |
| [INPUT_FIELD_TYPES_NOT_MERGEABLE](./input-field-types-not-mergeable.md)           | Error    | An input field has a different type in two source schemas.                                         |
| [INPUT_WITH_MISSING_ONEOF](./input-with-missing-oneof.md)                         | Error    | An input type is annotated with `@oneOf` in one source schema and not in another.                  |
| [INPUT_WITH_MISSING_REQUIRED_FIELDS](./input-with-missing-required-fields.md)     | Error    | A source schema defines an input type without a field that another source schema requires.         |
| [INTERFACE_FIELD_NO_IMPLEMENTATION](./interface-field-no-implementation.md)       | Error    | A merged object type does not define a field of an interface that it implements.                   |
| [INVALID_FIELD_SHARING](./invalid-field-sharing.md)                               | Error    | More than one source schema defines a field and not all mark it shareable.                         |
| [INVALID_GRAPHQL](./invalid-graphql.md)                                           | Error    | A source schema or its source schema extensions are not valid GraphQL.                             |
| [INVALID_MERGED_GRAPHQL](./invalid-merged-graphql.md)                             | Error    | The merged schema breaks a GraphQL type system rule that every source schema satisfies on its own. |
| [INVALID_SHAREABLE_USAGE](./invalid-shareable-usage.md)                           | Error    | A field of an interface type is marked as shareable.                                               |
| [IS_FIELDS_HAS_CONTEXT_PATH](./is-fields-has-context-path.md)                     | Error    | The `field` argument of an `@is` directive contains a context path.                                |
| [IS_INVALID_FIELDS](./is-invalid-fields.md)                                       | Error    | The field selection map of an `@is` directive does not resolve against the entity.                 |
| [IS_INVALID_FIELD_TYPE](./is-invalid-field-type.md)                               | Error    | The `field` argument of an `@is` directive is not a string.                                        |
| [IS_INVALID_SYNTAX](./is-invalid-syntax.md)                                       | Error    | The `field` argument of an `@is` directive is not a valid field selection map.                     |
| [IS_INVALID_USAGE](./is-invalid-usage.md)                                         | Error    | An `@is` directive is applied to an argument of a field that is not a lookup.                      |
| [KEY_DIRECTIVE_IN_FIELDS_ARGUMENT](./key-directive-in-fields-argument.md)         | Error    | The `fields` argument of a `@key` directive applies a directive to a selected field.               |
| [KEY_FIELDS_SELECT_INVALID_TYPE](./key-fields-select-invalid-type.md)             | Error    | The `fields` argument of a `@key` directive selects a field of a list, interface or union type.    |
| [KEY_INVALID_ARGUMENTS](./key-invalid-arguments.md)                               | Error    | The `fields` argument of a `@key` directive supplies invalid arguments to a selected field.        |
| [KEY_INVALID_FIELDS](./key-invalid-fields.md)                                     | Error    | The `fields` argument of a `@key` directive selects fields that do not exist on the type.          |
| [KEY_INVALID_FIELDS_TYPE](./key-invalid-fields-type.md)                           | Error    | The `fields` argument of a `@key` directive is not a string.                                       |
| [KEY_INVALID_SYNTAX](./key-invalid-syntax.md)                                     | Error    | The `fields` argument of a `@key` directive is not a valid selection set.                          |
| [LOOKUP_MUST_HAVE_ARGUMENTS](./lookup-must-have-arguments.md)                     | Error    | A field annotated with `@lookup` declares no arguments.                                            |
| [LOOKUP_RETURNS_LIST](./lookup-returns-list.md)                                   | Error    | A field annotated with `@lookup` returns a list.                                                   |
| [LOOKUP_RETURNS_NON_NULLABLE_TYPE](./lookup-returns-non-nullable-type.md)         | Warning  | A field annotated with `@lookup` returns a non-null type.                                          |
| [OUTPUT_FIELD_TYPES_NOT_MERGEABLE](./output-field-types-not-mergeable.md)         | Error    | The return types of a field in different source schemas cannot be unified.                         |
| [OVERRIDE_FROM_SELF](./override-from-self.md)                                     | Error    | An `@override` directive names its own source schema in `from`.                                    |
| [OVERRIDE_ON_INTERFACE](./override-on-interface.md)                               | Error    | A field of an interface type is annotated with `@override`.                                        |
| [ROOT_MUTATION_USED](./root-mutation-used.md)                                     | Error    | The root mutation type of a source schema is not named `Mutation`.                                 |
| [ROOT_QUERY_USED](./root-query-used.md)                                           | Error    | The root query type of a source schema is not named `Query`.                                       |
| [ROOT_SUBSCRIPTION_USED](./root-subscription-used.md)                             | Error    | The root subscription type of a source schema is not named `Subscription`.                         |
| [SPECIFIED_BY_URL_MISMATCH](./specified-by-url-mismatch.md)                       | Warning  | A scalar type declares different `@specifiedBy` URLs in two source schemas.                        |
| [TYPE_KIND_MISMATCH](./type-kind-mismatch.md)                                     | Error    | The same type name is a different kind of type in two source schemas.                              |
| [UNREACHABLE_SOURCE_FIELD](./unreachable-source-field.md)                         | Error    | A source schema declares a field on a type that it cannot reach from its root types.               |
| [UNSATISFIABLE_QUERY_PATH](./unsatisfiable-query-path.md)                         | Error    | A reachable field cannot be resolved through the available lookups.                                |
