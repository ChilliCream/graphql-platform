# Download_GraphQL_SemanticNonNull_Schema_Should_ReturnBadRequest_When_SpecVersionIsInvalid

```text
Headers:
Content-Type: application/graphql-response+json; charset=utf-8
Content-Length: 265
-------------------------->
Status Code: BadRequest
-------------------------->
{"errors":[{"message":"The spec version 'invalid' is not supported. Supported values: 'october-2021', 'september-2025', 'september-2026'.","extensions":{"code":"HC0134","specVersion":"invalid","supportedValues":["october-2021","september-2025","september-2026"]}}]}
```
