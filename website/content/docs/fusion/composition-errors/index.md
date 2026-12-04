---
title: "Composition Errors"
description: "Every diagnostic that Fusion composition reports, with an example and the fix for each."
---

Composition reports each problem it finds in the source schemas as a diagnostic. A diagnostic has a message that names the affected type, field or source schema, and a stable code such as `INVALID_FIELD_SHARING`.

Every code has a page with an example that produces the diagnostic, the fix for the example, and links to the concept behind it.

| Code                                                                                | Severity | Description                                                                                                            |
| ----------------------------------------------------------------------------------- | -------- | ---------------------------------------------------------------------------------------------------------------------- |
| [CONTEXT_NAME_INVALID](./context-name-invalid.md)                                   | Error    | The name of a `@context` directive does not start with a letter or contains a character other than letters and digits. |
| [CONTEXT_ON_INTERFACE_OBJECT](./context-on-interface-object.md)                     | Error    | An object type that is annotated with `@interfaceObject` is also annotated with `@context`.                            |
| [ENUM_VALUES_MISMATCH](./enum-values-mismatch.md)                                   | Error    | An enum type does not define the same values in every source schema that defines it.                                   |
| [EXTERNAL_ARGUMENT_DEFAULT_MISMATCH](./external-argument-default-mismatch.md)       | Error    | An argument of an `@external` field has a different default value than in the source schema that defines the field.    |
| [EXTERNAL_ARGUMENT_MISSING](./external-argument-missing.md)                         | Error    | An `@external` field does not declare an argument of the field in the source schema that defines it.                   |
| [EXTERNAL_ARGUMENT_TYPE_MISMATCH](./external-argument-type-mismatch.md)             | Error    | An argument of an `@external` field has a different type than in the source schema that defines the field.             |
| [EXTERNAL_MISSING_ON_BASE](./external-missing-on-base.md)                           | Error    | A field marked `@external` is not defined without `@external` in any other source schema.                              |
| [EXTERNAL_ON_INTERFACE](./external-on-interface.md)                                 | Error    | A field of an interface type is marked `@external`.                                                                    |
| [EXTERNAL_OVERRIDE_COLLISION](./external-override-collision.md)                     | Error    | A field is marked with both `@external` and `@override`.                                                               |
| [EXTERNAL_PROVIDES_COLLISION](./external-provides-collision.md)                     | Error    | A field is marked with both `@external` and `@provides`.                                                               |
| [EXTERNAL_REQUIRE_COLLISION](./external-require-collision.md)                       | Error    | An `@external` field has an argument that is annotated with `@require`.                                                |
| [EXTERNAL_TYPE_MISMATCH](./external-type-mismatch.md)                               | Error    | An `@external` field has a different type than the field in the source schema that defines it.                         |
| [EXTERNAL_UNUSED](./external-unused.md)                                             | Error    | An `@external` field is not referenced by any `@provides` or `@require` of its source schema.                          |
| [FIELD_ARGUMENT_NOT_SHARED](./field-argument-not-shared.md)                         | Warning  | An optional argument of a field is not defined in every source schema that defines the field.                          |
| [FIELD_ARGUMENT_TYPES_NOT_MERGEABLE](./field-argument-types-not-mergeable.md)       | Error    | An argument of a field has a different type in two source schemas.                                                     |
| [FIELD_WITH_MISSING_REQUIRED_ARGUMENT](./field-with-missing-required-argument.md)   | Error    | A source schema does not define an argument that another source schema requires on the same field.                     |
| [INPUT_FIELD_DEFAULT_MISMATCH](./input-field-default-mismatch.md)                   | Error    | An input field has different default values in two source schemas.                                                     |
| [INPUT_FIELD_NOT_SHARED](./input-field-not-shared.md)                               | Warning  | An optional input field is not defined in every source schema that defines the input type.                             |
| [INPUT_FIELD_TYPES_NOT_MERGEABLE](./input-field-types-not-mergeable.md)             | Error    | An input field has a different type in two source schemas.                                                             |
| [INPUT_WITH_MISSING_ONEOF](./input-with-missing-oneof.md)                           | Error    | An input type is annotated with `@oneOf` in one source schema and not in another.                                      |
| [INPUT_WITH_MISSING_REQUIRED_FIELDS](./input-with-missing-required-fields.md)       | Error    | A source schema defines an input type without a field that another source schema requires.                             |
| [INTERFACE_FIELD_NO_IMPLEMENTATION](./interface-field-no-implementation.md)         | Error    | A merged object type does not define a field of an interface that it implements.                                       |
| [INVALID_FIELD_SHARING](./invalid-field-sharing.md)                                 | Error    | More than one source schema defines a field and not all mark it shareable.                                             |
| [INVALID_GRAPHQL](./invalid-graphql.md)                                             | Error    | A source schema or its source schema extensions are not valid GraphQL.                                                 |
| [INVALID_MERGED_GRAPHQL](./invalid-merged-graphql.md)                               | Error    | The merged schema breaks a GraphQL type system rule that every source schema satisfies on its own.                     |
| [INVALID_SHAREABLE_USAGE](./invalid-shareable-usage.md)                             | Error    | A field of an interface type is marked as shareable.                                                                   |
| [IS_FIELDS_HAS_CONTEXT_PATH](./is-fields-has-context-path.md)                       | Error    | The `field` argument of an `@is` directive contains a context path.                                                    |
| [IS_INVALID_FIELDS](./is-invalid-fields.md)                                         | Error    | The field selection map of an `@is` directive does not resolve against the entity.                                     |
| [IS_INVALID_FIELD_TYPE](./is-invalid-field-type.md)                                 | Error    | The `field` argument of an `@is` directive is not a string.                                                            |
| [IS_INVALID_SYNTAX](./is-invalid-syntax.md)                                         | Error    | The `field` argument of an `@is` directive is not a valid field selection map.                                         |
| [IS_INVALID_USAGE](./is-invalid-usage.md)                                           | Error    | An `@is` directive is applied to an argument of a field that is not a lookup.                                          |
| [KEY_DIRECTIVE_IN_FIELDS_ARGUMENT](./key-directive-in-fields-argument.md)           | Error    | The `fields` argument of a `@key` directive applies a directive to a selected field.                                   |
| [KEY_FIELDS_SELECT_INVALID_TYPE](./key-fields-select-invalid-type.md)               | Error    | The `fields` argument of a `@key` directive selects a field of a list, interface or union type.                        |
| [KEY_INVALID_ARGUMENTS](./key-invalid-arguments.md)                                 | Error    | The `fields` argument of a `@key` directive supplies invalid arguments to a selected field.                            |
| [KEY_INVALID_FIELDS](./key-invalid-fields.md)                                       | Error    | The `fields` argument of a `@key` directive selects fields that do not exist on the type.                              |
| [KEY_INVALID_FIELDS_TYPE](./key-invalid-fields-type.md)                             | Error    | The `fields` argument of a `@key` directive is not a string.                                                           |
| [KEY_INVALID_SYNTAX](./key-invalid-syntax.md)                                       | Error    | The `fields` argument of a `@key` directive is not a valid selection set.                                              |
| [LOOKUP_MUST_HAVE_ARGUMENTS](./lookup-must-have-arguments.md)                       | Error    | A field annotated with `@lookup` declares no arguments.                                                                |
| [LOOKUP_RETURNS_LIST](./lookup-returns-list.md)                                     | Error    | A field annotated with `@lookup` returns a list.                                                                       |
| [LOOKUP_RETURNS_NON_NULLABLE_TYPE](./lookup-returns-non-nullable-type.md)           | Warning  | A field annotated with `@lookup` returns a non-null type.                                                              |
| [OUTPUT_FIELD_TYPES_NOT_MERGEABLE](./output-field-types-not-mergeable.md)           | Error    | The return types of a field in different source schemas cannot be unified.                                             |
| [OVERRIDE_FROM_SELF](./override-from-self.md)                                       | Error    | An `@override` directive names its own source schema in `from`.                                                        |
| [OVERRIDE_ON_INTERFACE](./override-on-interface.md)                                 | Error    | A field of an interface type is annotated with `@override`.                                                            |
| [PROVIDES_DIRECTIVE_IN_FIELDS_ARGUMENT](./provides-directive-in-fields-argument.md) | Error    | The `fields` argument of a `@provides` directive applies a directive to a selected field.                              |
| [PROVIDES_FIELDS_HAS_ARGUMENTS](./provides-fields-has-arguments.md)                 | Error    | The `fields` argument of a `@provides` directive selects a field that has arguments.                                   |
| [PROVIDES_FIELDS_MISSING_EXTERNAL](./provides-fields-missing-external.md)           | Error    | The `fields` argument of a `@provides` directive selects a field that is not marked `@external`.                       |
| [PROVIDES_INVALID_FIELDS](./provides-invalid-fields.md)                             | Error    | The `fields` argument of a `@provides` directive selects fields that do not exist on the returned type.                |
| [PROVIDES_INVALID_FIELDS_TYPE](./provides-invalid-fields-type.md)                   | Error    | The `fields` argument of a `@provides` directive is not a string.                                                      |
| [PROVIDES_INVALID_SYNTAX](./provides-invalid-syntax.md)                             | Error    | The `fields` argument of a `@provides` directive is not a valid selection set.                                         |
| [PROVIDES_ON_NON_COMPOSITE_FIELD](./provides-on-non-composite-field.md)             | Error    | A field that does not return an object, interface or union type has a `@provides` directive.                           |
| [REQUIRE_CONTEXT_DEFAULT_VALUE](./require-context-default-value.md)                 | Error    | An argument that reads from a context has a default value.                                                             |
| [REQUIRE_CONTEXT_NOT_SET](./require-context-not-set.md)                             | Error    | A `@require` directive reads a context that no type of its source schema sets.                                         |
| [REQUIRE_CONTEXT_ON_INTERFACE](./require-context-on-interface.md)                   | Error    | An argument of an interface field, or of a field that implements an interface field, reads from a context.             |
| [REQUIRE_INVALID_FIELDS](./require-invalid-fields.md)                               | Error    | The field selection map of a `@require` directive does not resolve against the composed schema.                        |
| [REQUIRE_INVALID_FIELD_TYPE](./require-invalid-field-type.md)                       | Error    | The `field` argument of a `@require` directive is not a string.                                                        |
| [REQUIRE_INVALID_SYNTAX](./require-invalid-syntax.md)                               | Error    | The `field` argument of a `@require` directive is not a valid field selection map.                                     |
| [ROOT_MUTATION_USED](./root-mutation-used.md)                                       | Error    | The root mutation type of a source schema is not named `Mutation`.                                                     |
| [ROOT_QUERY_USED](./root-query-used.md)                                             | Error    | The root query type of a source schema is not named `Query`.                                                           |
| [ROOT_SUBSCRIPTION_USED](./root-subscription-used.md)                               | Error    | The root subscription type of a source schema is not named `Subscription`.                                             |
| [SPECIFIED_BY_URL_MISMATCH](./specified-by-url-mismatch.md)                         | Warning  | A scalar type declares different `@specifiedBy` URLs in two source schemas.                                            |
| [TYPE_KIND_MISMATCH](./type-kind-mismatch.md)                                       | Error    | The same type name is a different kind of type in two source schemas.                                                  |
| [UNREACHABLE_SOURCE_FIELD](./unreachable-source-field.md)                           | Error    | A source schema declares a field on a type that it cannot reach from its root types.                                   |
| [UNSATISFIABLE_QUERY_PATH](./unsatisfiable-query-path.md)                           | Error    | A reachable field cannot be resolved through the available lookups.                                                    |
