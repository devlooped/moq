---
title: Diagnostics
---

# Diagnostics

The package includes analyzers and a source generator. Check the diagnostic
ID in the build output or editor, then use the corresponding fix.

## Setups and verification

| ID | What to change |
| --- | --- |
| MOQ001 | Apply the suggested typed setup when the lambda can be simplified. |
| MOQ002 | A wrapper member hides the contract member. Use `Setup(() => mock.Object.Member(...))`. |
| MOQ004 | Replace a queue matcher such as `Any<int>()` with `Arg<int>.Any` in a typed call. |
| MOQ005 | A descriptor was boxed as a value. Match the declared parameter type, for example `Arg<object>.Is(o => o is int)`. |
| MOQ006 | A null literal selected a predicate. Use `Arg<string?>.Equal(null)` for a null string. |
| MOQ007 | Finish a discarded verification selector with an [occurrence assertion](verification.md), for example `calc.Verify.TurnedOn.Add().Once()`. |
| MOQ008 | A property setup was assigned to another setup. Supply a constant or use `.Get().Returns(value)`. |
| MOQ009 | A fluent operation hides a child member. Qualify the member on its declaring type, as in `IChild.Once(parent.Child)`. |
| MOQ012 | More than one overload fits a chain. Specify the argument type with a cast or a typed descriptor. |
| MOQ013 | A default argument could consume a queue matcher. [Use a positional typed setup](migration.md) to remove the ambiguity. |

## Project settings

| ID | What to change |
| --- | --- |
| MOQ003 | For signatures with pointers or ref structs, enable compile-time Stunts and `AllowUnsafeBlocks`. |
| MOQ010 | Select C# 14 or later for typed members, or use [lambda setups](migration.md). |
| MOQ011 | Restore compile-time generation or install `Moq.DynamicProxy`. Visual Basic requires the latter. |
| MOQ015 | Set `LangVersion` to 8 or later. Every C# project that gets Moq needs it, also through another project. |
| MOQ101 | Moq 5 supplies a partial `Microsoft.CodeAnalysis.EmbeddedAttribute`. Apply **Add partial keyword** to your declaration to resolve CS0260. |

See [proxy options](generation.md) for the relationship between language
version, package selection and source generation.
