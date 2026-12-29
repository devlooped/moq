using System;
using Stunts;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class TypeWildcardTests
    {
        void Execute<T>() { }
        void Other<T>() { }

        MockSetup Setup(Action method) => new(new MethodInvocation(this, method.Method), Array.Empty<IArgumentMatcher>());

        [Fact]
        public void WildcardApplicabilityDoesNotChangeSetupIdentity()
        {
            var wildcard = Setup(Execute<AnyType>);
            var exact = Setup(Execute<string>);

            Assert.True(wildcard.AppliesTo(exact.Invocation));
            Assert.False(exact.AppliesTo(wildcard.Invocation));
            Assert.False(wildcard.AppliesTo(Setup(Other<string>).Invocation));
            Assert.NotEqual(wildcard, exact);
            Assert.Equal(wildcard, Setup(Execute<AnyType>));
            Assert.Contains("Execute<AnyType>", wildcard.ToString());
        }

        [Fact]
        public void TypedPredicateUsesDelegateEqualityAndRejectsIncompatibleValues()
        {
            Func<object?, Type, bool> condition = (v, t) => t == typeof(int) && Equals(v, 7);
            var matcher = new TypedPredicateMatcher<int>(condition);
            var other = new TypedPredicateMatcher<int>(condition);
            Assert.Equal(matcher, other);
            Assert.Equal(matcher.GetHashCode(), other.GetHashCode());
            Assert.NotEqual(matcher, new TypedPredicateMatcher<int>((_, _) => true));
            Assert.True(matcher.Matches(7));
            Assert.False(matcher.Matches(8));
            Assert.False(new TypedPredicateMatcher<int>((_, _) => true).Matches("7"));
        }
    }
}
