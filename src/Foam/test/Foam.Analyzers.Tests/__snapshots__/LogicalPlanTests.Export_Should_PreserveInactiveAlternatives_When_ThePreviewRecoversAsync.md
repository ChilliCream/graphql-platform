# Export_Should_PreserveInactiveAlternatives_When_ThePreviewRecoversAsync

## Input · preview composition

```csharp
using Foam;

namespace ProjectTracker.Inspection;

[Step]
internal sealed partial record PreviewProject(int Id, bool AllowPlaceholder)
{
    private IStep<Project> Execute()
        => AllowPlaceholder
            ? new FindOrPreview(Id)
            : new FindOrPreview(Id).Then(project => Projects.GetById(project.Id));
}

```

## Input · project lookup

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    private sealed class Writable;

    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
            => store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
    }

    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}

```

## Output · plan JSON

```json
{
  "kind": "Conditional",
  "location": {
    "path": "PreviewProject.cs",
    "line": 9,
    "column": 12
  },
  "children": [
    {
      "kind": "Ok",
      "location": {
        "path": "PreviewProject.cs",
        "line": 9,
        "column": 12
      },
      "children": []
    },
    {
      "kind": "Call",
      "location": {
        "path": "PreviewProject.cs",
        "line": 10,
        "column": 15
      },
      "name": "FindOrPreview",
      "contract": {
        "services": [],
        "hasCompleteServices": true,
        "dispatchedChildInput": -1,
        "requiresResources": [],
        "optionalResources": [],
        "providesResources": [],
        "requiresScope": [],
        "ensuresResult": [],
        "requiresResult": [],
        "inputConditions": []
      },
      "declaredErrors": [],
      "parametersRead": [],
      "children": [
        {
          "kind": "Then",
          "location": {
            "path": "FindOrPreview.cs",
            "line": 10,
            "column": 12
          },
          "children": [
            {
              "kind": "Ok",
              "location": {
                "path": "FindOrPreview.cs",
                "line": 10,
                "column": 12
              },
              "children": []
            },
            {
              "kind": "Lambda",
              "location": {
                "path": "FindOrPreview.cs",
                "line": 10,
                "column": 12
              },
              "children": [
                {
                  "kind": "Parameter",
                  "location": {
                    "path": "FindOrPreview.cs",
                    "line": 10,
                    "column": 12
                  },
                  "name": "__prepared",
                  "children": []
                },
                {
                  "kind": "OrElse",
                  "location": {
                    "path": "FindOrPreview.cs",
                    "line": 10,
                    "column": 12
                  },
                  "children": [
                    {
                      "kind": "Call",
                      "location": {
                        "path": "FindOrPreview.cs",
                        "line": 10,
                        "column": 12
                      },
                      "name": "GetById",
                      "contract": {
                        "services": [
                          "ProjectTracker.ProjectStore"
                        ],
                        "hasCompleteServices": true,
                        "dispatchedChildInput": -1,
                        "requiresResources": [],
                        "optionalResources": [],
                        "providesResources": [],
                        "requiresScope": [],
                        "ensuresResult": [],
                        "requiresResult": [],
                        "inputConditions": []
                      },
                      "declaredErrors": [
                        "ProjectTracker.ProjectNotFound"
                      ],
                      "parametersRead": [
                        "__prepared"
                      ],
                      "children": []
                    },
                    {
                      "kind": "Lambda",
                      "location": {
                        "path": "FindOrPreview.cs",
                        "line": 13,
                        "column": 17
                      },
                      "children": [
                        {
                          "kind": "Parameter",
                          "location": {
                            "path": "FindOrPreview.cs",
                            "line": 10,
                            "column": 12
                          },
                          "name": "error",
                          "children": []
                        },
                        {
                          "kind": "Then",
                          "location": {
                            "path": "FindOrPreview.cs",
                            "line": 13,
                            "column": 17
                          },
                          "children": [
                            {
                              "kind": "Ok",
                              "location": {
                                "path": "FindOrPreview.cs",
                                "line": 13,
                                "column": 17
                              },
                              "children": []
                            },
                            {
                              "kind": "Lambda",
                              "location": {
                                "path": "FindOrPreview.cs",
                                "line": 13,
                                "column": 17
                              },
                              "children": [
                                {
                                  "kind": "Parameter",
                                  "location": {
                                    "path": "FindOrPreview.cs",
                                    "line": 13,
                                    "column": 17
                                  },
                                  "name": "__prepared2",
                                  "children": []
                                },
                                {
                                  "kind": "Switch",
                                  "location": {
                                    "path": "FindOrPreview.cs",
                                    "line": 13,
                                    "column": 17
                                  },
                                  "children": [
                                    {
                                      "kind": "Ok",
                                      "location": {
                                        "path": "FindOrPreview.cs",
                                        "line": 13,
                                        "column": 17
                                      },
                                      "children": []
                                    },
                                    {
                                      "kind": "Then",
                                      "location": {
                                        "path": "FindOrPreview.cs",
                                        "line": 15,
                                        "column": 37
                                      },
                                      "children": [
                                        {
                                          "kind": "Ok",
                                          "location": {
                                            "path": "FindOrPreview.cs",
                                            "line": 15,
                                            "column": 37
                                          },
                                          "children": []
                                        },
                                        {
                                          "kind": "Lambda",
                                          "location": {
                                            "path": "FindOrPreview.cs",
                                            "line": 15,
                                            "column": 37
                                          },
                                          "children": [
                                            {
                                              "kind": "Parameter",
                                              "location": {
                                                "path": "FindOrPreview.cs",
                                                "line": 15,
                                                "column": 37
                                              },
                                              "name": "e",
                                              "children": []
                                            },
                                            {
                                              "kind": "Then",
                                              "location": {
                                                "path": "FindOrPreview.cs",
                                                "line": 15,
                                                "column": 42
                                              },
                                              "children": [
                                                {
                                                  "kind": "Ok",
                                                  "location": {
                                                    "path": "FindOrPreview.cs",
                                                    "line": 15,
                                                    "column": 42
                                                  },
                                                  "children": []
                                                },
                                                {
                                                  "kind": "Lambda",
                                                  "location": {
                                                    "path": "FindOrPreview.cs",
                                                    "line": 15,
                                                    "column": 42
                                                  },
                                                  "children": [
                                                    {
                                                      "kind": "Parameter",
                                                      "location": {
                                                        "path": "FindOrPreview.cs",
                                                        "line": 15,
                                                        "column": 42
                                                      },
                                                      "name": "__prepared3",
                                                      "children": []
                                                    },
                                                    {
                                                      "kind": "Ok",
                                                      "location": {
                                                        "path": "FindOrPreview.cs",
                                                        "line": 15,
                                                        "column": 42
                                                      },
                                                      "children": []
                                                    }
                                                  ]
                                                }
                                              ]
                                            }
                                          ]
                                        }
                                      ]
                                    },
                                    {
                                      "kind": "Fail",
                                      "location": {
                                        "path": "FindOrPreview.cs",
                                        "line": 16,
                                        "column": 26
                                      },
                                      "children": []
                                    },
                                    {
                                      "kind": "Ok",
                                      "children": []
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
          ]
        }
      ]
    },
    {
      "kind": "Then",
      "location": {
        "path": "PreviewProject.cs",
        "line": 11,
        "column": 15
      },
      "children": [
        {
          "kind": "Ok",
          "location": {
            "path": "PreviewProject.cs",
            "line": 11,
            "column": 15
          },
          "children": []
        },
        {
          "kind": "Lambda",
          "location": {
            "path": "PreviewProject.cs",
            "line": 11,
            "column": 15
          },
          "children": [
            {
              "kind": "Parameter",
              "location": {
                "path": "PreviewProject.cs",
                "line": 11,
                "column": 15
              },
              "name": "__prepared",
              "children": []
            },
            {
              "kind": "Then",
              "location": {
                "path": "PreviewProject.cs",
                "line": 11,
                "column": 15
              },
              "children": [
                {
                  "kind": "Call",
                  "location": {
                    "path": "PreviewProject.cs",
                    "line": 11,
                    "column": 15
                  },
                  "name": "FindOrPreview",
                  "contract": {
                    "services": [],
                    "hasCompleteServices": true,
                    "dispatchedChildInput": -1,
                    "requiresResources": [],
                    "optionalResources": [],
                    "providesResources": [],
                    "requiresScope": [],
                    "ensuresResult": [],
                    "requiresResult": [],
                    "inputConditions": []
                  },
                  "declaredErrors": [],
                  "parametersRead": [
                    "__prepared"
                  ],
                  "children": [
                    {
                      "kind": "Then",
                      "location": {
                        "path": "FindOrPreview.cs",
                        "line": 10,
                        "column": 12
                      },
                      "children": [
                        {
                          "kind": "Ok",
                          "location": {
                            "path": "FindOrPreview.cs",
                            "line": 10,
                            "column": 12
                          },
                          "children": []
                        },
                        {
                          "kind": "Lambda",
                          "location": {
                            "path": "FindOrPreview.cs",
                            "line": 10,
                            "column": 12
                          },
                          "children": [
                            {
                              "kind": "Parameter",
                              "location": {
                                "path": "FindOrPreview.cs",
                                "line": 10,
                                "column": 12
                              },
                              "name": "__prepared",
                              "children": []
                            },
                            {
                              "kind": "OrElse",
                              "location": {
                                "path": "FindOrPreview.cs",
                                "line": 10,
                                "column": 12
                              },
                              "children": [
                                {
                                  "kind": "Call",
                                  "location": {
                                    "path": "FindOrPreview.cs",
                                    "line": 10,
                                    "column": 12
                                  },
                                  "name": "GetById",
                                  "contract": {
                                    "services": [
                                      "ProjectTracker.ProjectStore"
                                    ],
                                    "hasCompleteServices": true,
                                    "dispatchedChildInput": -1,
                                    "requiresResources": [],
                                    "optionalResources": [],
                                    "providesResources": [],
                                    "requiresScope": [],
                                    "ensuresResult": [],
                                    "requiresResult": [],
                                    "inputConditions": []
                                  },
                                  "declaredErrors": [
                                    "ProjectTracker.ProjectNotFound"
                                  ],
                                  "parametersRead": [
                                    "__prepared"
                                  ],
                                  "children": []
                                },
                                {
                                  "kind": "Lambda",
                                  "location": {
                                    "path": "FindOrPreview.cs",
                                    "line": 13,
                                    "column": 17
                                  },
                                  "children": [
                                    {
                                      "kind": "Parameter",
                                      "location": {
                                        "path": "FindOrPreview.cs",
                                        "line": 10,
                                        "column": 12
                                      },
                                      "name": "error",
                                      "children": []
                                    },
                                    {
                                      "kind": "Then",
                                      "location": {
                                        "path": "FindOrPreview.cs",
                                        "line": 13,
                                        "column": 17
                                      },
                                      "children": [
                                        {
                                          "kind": "Ok",
                                          "location": {
                                            "path": "FindOrPreview.cs",
                                            "line": 13,
                                            "column": 17
                                          },
                                          "children": []
                                        },
                                        {
                                          "kind": "Lambda",
                                          "location": {
                                            "path": "FindOrPreview.cs",
                                            "line": 13,
                                            "column": 17
                                          },
                                          "children": [
                                            {
                                              "kind": "Parameter",
                                              "location": {
                                                "path": "FindOrPreview.cs",
                                                "line": 13,
                                                "column": 17
                                              },
                                              "name": "__prepared2",
                                              "children": []
                                            },
                                            {
                                              "kind": "Switch",
                                              "location": {
                                                "path": "FindOrPreview.cs",
                                                "line": 13,
                                                "column": 17
                                              },
                                              "children": [
                                                {
                                                  "kind": "Ok",
                                                  "location": {
                                                    "path": "FindOrPreview.cs",
                                                    "line": 13,
                                                    "column": 17
                                                  },
                                                  "children": []
                                                },
                                                {
                                                  "kind": "Then",
                                                  "location": {
                                                    "path": "FindOrPreview.cs",
                                                    "line": 15,
                                                    "column": 37
                                                  },
                                                  "children": [
                                                    {
                                                      "kind": "Ok",
                                                      "location": {
                                                        "path": "FindOrPreview.cs",
                                                        "line": 15,
                                                        "column": 37
                                                      },
                                                      "children": []
                                                    },
                                                    {
                                                      "kind": "Lambda",
                                                      "location": {
                                                        "path": "FindOrPreview.cs",
                                                        "line": 15,
                                                        "column": 37
                                                      },
                                                      "children": [
                                                        {
                                                          "kind": "Parameter",
                                                          "location": {
                                                            "path": "FindOrPreview.cs",
                                                            "line": 15,
                                                            "column": 37
                                                          },
                                                          "name": "e",
                                                          "children": []
                                                        },
                                                        {
                                                          "kind": "Then",
                                                          "location": {
                                                            "path": "FindOrPreview.cs",
                                                            "line": 15,
                                                            "column": 42
                                                          },
                                                          "children": [
                                                            {
                                                              "kind": "Ok",
                                                              "location": {
                                                                "path": "FindOrPreview.cs",
                                                                "line": 15,
                                                                "column": 42
                                                              },
                                                              "children": []
                                                            },
                                                            {
                                                              "kind": "Lambda",
                                                              "location": {
                                                                "path": "FindOrPreview.cs",
                                                                "line": 15,
                                                                "column": 42
                                                              },
                                                              "children": [
                                                                {
                                                                  "kind": "Parameter",
                                                                  "location": {
                                                                    "path": "FindOrPreview.cs",
                                                                    "line": 15,
                                                                    "column": 42
                                                                  },
                                                                  "name": "__prepared3",
                                                                  "children": []
                                                                },
                                                                {
                                                                  "kind": "Ok",
                                                                  "location": {
                                                                    "path": "FindOrPreview.cs",
                                                                    "line": 15,
                                                                    "column": 42
                                                                  },
                                                                  "children": []
                                                                }
                                                              ]
                                                            }
                                                          ]
                                                        }
                                                      ]
                                                    }
                                                  ]
                                                },
                                                {
                                                  "kind": "Fail",
                                                  "location": {
                                                    "path": "FindOrPreview.cs",
                                                    "line": 16,
                                                    "column": 26
                                                  },
                                                  "children": []
                                                },
                                                {
                                                  "kind": "Ok",
                                                  "children": []
                                                }
                                              ]
                                            }
                                          ]
                                        }
                                      ]
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                },
                {
                  "kind": "Lambda",
                  "location": {
                    "path": "PreviewProject.cs",
                    "line": 11,
                    "column": 53
                  },
                  "children": [
                    {
                      "kind": "Parameter",
                      "location": {
                        "path": "PreviewProject.cs",
                        "line": 11,
                        "column": 15
                      },
                      "name": "project",
                      "children": []
                    },
                    {
                      "kind": "Call",
                      "location": {
                        "path": "PreviewProject.cs",
                        "line": 11,
                        "column": 53
                      },
                      "name": "GetById",
                      "contract": {
                        "services": [
                          "ProjectTracker.ProjectStore"
                        ],
                        "hasCompleteServices": true,
                        "dispatchedChildInput": -1,
                        "requiresResources": [],
                        "optionalResources": [],
                        "providesResources": [],
                        "requiresScope": [],
                        "ensuresResult": [],
                        "requiresResult": [],
                        "inputConditions": []
                      },
                      "declaredErrors": [
                        "ProjectTracker.ProjectNotFound"
                      ],
                      "parametersRead": [
                        "project"
                      ],
                      "children": []
                    }
                  ]
                }
              ]
            }
          ]
        }
      ]
    }
  ]
}
```

## Output · plan diagram

```mermaid
flowchart TD
  n0["Conditional"]
  n0_0["Ok"]
  n0 --> n0_0
  n0_1["Call FindOrPreview"]
  n0_1_0["Then"]
  n0_1_0_0["Ok"]
  n0_1_0 --> n0_1_0_0
  n0_1_0_1["Lambda"]
  n0_1_0_1_0["Parameter __prepared"]
  n0_1_0_1 --> n0_1_0_1_0
  n0_1_0_1_1["OrElse"]
  n0_1_0_1_1_0["Call GetById"]
  n0_1_0_1_1 --> n0_1_0_1_1_0
  n0_1_0_1_1_1["Lambda"]
  n0_1_0_1_1_1_0["Parameter error"]
  n0_1_0_1_1_1 --> n0_1_0_1_1_1_0
  n0_1_0_1_1_1_1["Then"]
  n0_1_0_1_1_1_1_0["Ok"]
  n0_1_0_1_1_1_1 --> n0_1_0_1_1_1_1_0
  n0_1_0_1_1_1_1_1["Lambda"]
  n0_1_0_1_1_1_1_1_0["Parameter __prepared2"]
  n0_1_0_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1["Switch"]
  n0_1_0_1_1_1_1_1_1_0["Ok"]
  n0_1_0_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1_1["Then"]
  n0_1_0_1_1_1_1_1_1_1_0["Ok"]
  n0_1_0_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1_1_1["Lambda"]
  n0_1_0_1_1_1_1_1_1_1_1_0["Parameter e"]
  n0_1_0_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1_1_1_1["Then"]
  n0_1_0_1_1_1_1_1_1_1_1_1_0["Ok"]
  n0_1_0_1_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1_1_1_1_1["Lambda"]
  n0_1_0_1_1_1_1_1_1_1_1_1_1_0["Parameter __prepared3"]
  n0_1_0_1_1_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_1_1_0
  n0_1_0_1_1_1_1_1_1_1_1_1_1_1["Ok"]
  n0_1_0_1_1_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_1_1_1
  n0_1_0_1_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_1_1
  n0_1_0_1_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1_1
  n0_1_0_1_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1_1
  n0_1_0_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_1
  n0_1_0_1_1_1_1_1_1_2["Fail"]
  n0_1_0_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_2
  n0_1_0_1_1_1_1_1_1_3["Ok"]
  n0_1_0_1_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1_3
  n0_1_0_1_1_1_1_1 --> n0_1_0_1_1_1_1_1_1
  n0_1_0_1_1_1_1 --> n0_1_0_1_1_1_1_1
  n0_1_0_1_1_1 --> n0_1_0_1_1_1_1
  n0_1_0_1_1 --> n0_1_0_1_1_1
  n0_1_0_1 --> n0_1_0_1_1
  n0_1_0 --> n0_1_0_1
  n0_1 --> n0_1_0
  n0 --> n0_1
  n0_2["Then"]
  n0_2_0["Ok"]
  n0_2 --> n0_2_0
  n0_2_1["Lambda"]
  n0_2_1_0["Parameter __prepared"]
  n0_2_1 --> n0_2_1_0
  n0_2_1_1["Then"]
  n0_2_1_1_0["Call FindOrPreview"]
  n0_2_1_1_0_0["Then"]
  n0_2_1_1_0_0_0["Ok"]
  n0_2_1_1_0_0 --> n0_2_1_1_0_0_0
  n0_2_1_1_0_0_1["Lambda"]
  n0_2_1_1_0_0_1_0["Parameter __prepared"]
  n0_2_1_1_0_0_1 --> n0_2_1_1_0_0_1_0
  n0_2_1_1_0_0_1_1["OrElse"]
  n0_2_1_1_0_0_1_1_0["Call GetById"]
  n0_2_1_1_0_0_1_1 --> n0_2_1_1_0_0_1_1_0
  n0_2_1_1_0_0_1_1_1["Lambda"]
  n0_2_1_1_0_0_1_1_1_0["Parameter error"]
  n0_2_1_1_0_0_1_1_1 --> n0_2_1_1_0_0_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1["Then"]
  n0_2_1_1_0_0_1_1_1_1_0["Ok"]
  n0_2_1_1_0_0_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1["Lambda"]
  n0_2_1_1_0_0_1_1_1_1_1_0["Parameter __prepared2"]
  n0_2_1_1_0_0_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1["Switch"]
  n0_2_1_1_0_0_1_1_1_1_1_1_0["Ok"]
  n0_2_1_1_0_0_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1_1["Then"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_0["Ok"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1["Lambda"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_0["Parameter e"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1["Then"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_0["Ok"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1["Lambda"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1_0["Parameter __prepared3"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1_0
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1_1["Ok"]
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1_1_1_2["Fail"]
  n0_2_1_1_0_0_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_2
  n0_2_1_1_0_0_1_1_1_1_1_1_3["Ok"]
  n0_2_1_1_0_0_1_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1_3
  n0_2_1_1_0_0_1_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1_1 --> n0_2_1_1_0_0_1_1_1_1_1
  n0_2_1_1_0_0_1_1_1 --> n0_2_1_1_0_0_1_1_1_1
  n0_2_1_1_0_0_1_1 --> n0_2_1_1_0_0_1_1_1
  n0_2_1_1_0_0_1 --> n0_2_1_1_0_0_1_1
  n0_2_1_1_0_0 --> n0_2_1_1_0_0_1
  n0_2_1_1_0 --> n0_2_1_1_0_0
  n0_2_1_1 --> n0_2_1_1_0
  n0_2_1_1_1["Lambda"]
  n0_2_1_1_1_0["Parameter project"]
  n0_2_1_1_1 --> n0_2_1_1_1_0
  n0_2_1_1_1_1["Call GetById"]
  n0_2_1_1_1 --> n0_2_1_1_1_1
  n0_2_1_1 --> n0_2_1_1_1
  n0_2_1 --> n0_2_1_1
  n0_2 --> n0_2_1
  n0 --> n0_2

```

## Output · checks

```text
True at PreviewProject.cs:10:15 passes the ProjectNotFound rule.
False at PreviewProject.cs:11:15 can return ProjectNotFound.
Registered: ProjectTracker.ProjectStore

```
