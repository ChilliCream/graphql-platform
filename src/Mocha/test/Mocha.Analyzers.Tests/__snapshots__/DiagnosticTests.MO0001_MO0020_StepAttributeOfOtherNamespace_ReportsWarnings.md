# MO0001_MO0020_StepAttributeOfOtherNamespace_ReportsWarnings

```json
[
  {
    "Id": "MO0001",
    "Title": "Missing handler for message type",
    "Severity": "Warning",
    "WarningLevel": 1,
    "Location": ": (9,22)-(9,33)",
    "MessageFormat": "Message type '{0}' has no registered handler",
    "Message": "Message type 'global::TestApp.DeleteOrder' has no registered handler",
    "Category": "Mediator",
    "CustomTags": []
  },
  {
    "Id": "MO0020",
    "Title": "Command/query sent but no handler found",
    "Severity": "Warning",
    "WarningLevel": 1,
    "Location": ": (14,17)-(14,78)",
    "MessageFormat": "Type '{0}' is sent via {1} but no handler was found in this assembly. Ensure a handler is registered.",
    "Message": "Type 'global::TestApp.DeleteOrder' is sent via MediatorSend but no handler was found in this assembly. Ensure a handler is registered.",
    "Category": "Mediator",
    "CustomTags": []
  }
]
```
