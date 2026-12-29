# Setup migration coverage

The generated surface requires C# 14. These mappings describe the migration boundary for the generated API. The tests below use the merged positional argument descriptors. A blank history and unavailable recording have different verification semantics.

| Scenario | Replacement or remaining gap | Evidence |
| --- | --- | --- |
| Method, property and indexer setups | Use generated members, Get and Set. C# 14 uses Item for indexers. | Moq.Tests/TypedSetupTests.cs, DeferredPropertyAndIndexerAccessorsRetainKeyDescriptorsWithoutQueue and PropertySetterCallback |
| SetupRef with ref or out | Use ref Arg<T> inputs and out discards on the generated member. Keep the typed delegate for the handler. | TypedSetupTests.ByReferenceDescriptorsPreserveModifiersAndKeepCallerVariablesUnchanged and ReturnsFromRefOutHandlerWithMatchers |
| Expanded params and whole arrays | Use positional descriptors for elements or one descriptor for the array. | TypedSetupTests.ParamsMatchesOrderedElementsSnapshotsAndOffersWholeArrayOverload |
| Strict setup with no configured return | Register the terminal member without materializing a child. | TypedSetupTests.BareTypedSetupSatisfiesStrictMock and SetupOfMockableMemberCreatesNoMock |
| Recursive setup and getter constants | Navigate through the setup handles. Assignment configures a getter. Explicit Get().Returns works for unsupported conversions. | RecursiveSurfaceTests.AssignsReadOnlyGetterAndReusesChildAcrossEquivalentMatchers |
| Verify.Called and Verify.NotCalled | Use a root Verify path and an explicit terminal constraint. A missing intermediate call contributes zero. | RecursiveSurfaceTests.EmptyPathDoesNotConfigureOrRecordAnything |
| Recursive verification through a previously returned child | Follow recorded return identities. Shared children count once per segment. | RecursiveSurfaceTests.FollowsHistoricalChildrenAndCountsSharedChildOnce |
| InvocationsFor | Count checks translate to verification. A caller enumerating actual invocation objects still needs an SDK query. | Moq.Tests/MoqTests.cs and RecursiveMocksTests.cs |
| using (Setup()) and helper-driven blocks | Explicit navigation covers named children. An arbitrary helper taking the real contract can execute multiple intercepted calls and cannot be translated by a generated receiver alone. | RecursiveMocksTests.CanSetupRecursiveMockMethodInSetupScope and SetupTests.cs |
| Runtime-only contracts and earlier languages | No generated receiver exists for a contract unknown at compilation. Preserve syntax setup for these callers pending an SDK alternative. | Acceptance/Dynamic targets C# 8 and Acceptance/Dynamic.Basic exercises Visual Basic SetupRef |
| Event raising versus add/remove setup | Generated Raise members cover raising. Configuring or verifying subscriptions separately needs accessor APIs. | TypedSetupTests.RaisesEvents and v4 MockedEventsFixture |
| Property tracking | A constant getter and a configured setter do not establish mutable storage. Retain the existing stub behavior. | Acceptance/Compiled/Tests.cs StubProperties and v4 Mock<T>.SetupProperty |
| Call order and sequences | A callback can compute successive returns. Ordered cross-mock verification needs shared sequencing behavior. | v4 MockSequenceFixture and SequenceExtensionsFixture |
| Async Result paths | Configure the returned task directly. Traversal through a task result needs an awaitable adapter. | v4 Async/AwaitableFixture |
| Protected contracts | On .NET 10+ with C# 14+, [set up overridable protected members](guide/generation.md#mock-protected-members) with `mock.Load(7).Returns("sample")` and verify with `mock.Verify.Load(7).Once()`. | ProtectedSetupTests.FindCallsLoad on both proxy engines |
| Generic type matchers | Arg<T> describes values. Matching arbitrary closed generic instantiations needs type matching at invocation time. | v4 CustomTypeMatchersFixture and NestedTypeMatchersFixture |
| LINQ to Mocks | Translating a query expression remains outside generated member calls. | v4 Linq/QueryableMocksFixture |

Keep the ambient syntax, matcher queue and verifier-clone paths while the older-language acceptance projects, helper-driven scopes and invocation queries depend on them. A deletion requires executable replacement coverage for each remaining caller. Isolated one-shot capture remains part of the generated API independently.
