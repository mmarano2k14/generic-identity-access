using IdentityAccess.Application.Authorization;
using Head = IdentityAccess.Application.Authorization.ServiceMandateHeadState;
using Membership = IdentityAccess.Application.Authorization.ServiceResourceMembership;
using Mode = IdentityAccess.Application.Authorization.ServiceMandateMode;
using Route = IdentityAccess.Application.Authorization.ServiceMandatePath;
using Reason = IdentityAccess.Application.Authorization.ServiceMandateReason;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceMandateSelectionTests
    {
        private static ServiceMandateSelectionInput Inherited =>
            new(Mode.Inherit, true, true, false, Membership.Enrolled, Head.Missing, Head.Current);

        private static void Denied(ServiceMandateSelectionInput input, Reason reason)
        {
            var result = ServiceMandateSelection.Select(input);
            Assert.Equal(Route.None, result.Path);
            Assert.Equal(reason, result.Reason);
        }

        [Fact]
        public void Explicit_enrollment_selects_parent_only_for_current_target()
        {
            var selected = ServiceMandateSelection.Select(Inherited);
            Assert.Equal(Route.Tenant, selected.Path);
            Assert.Equal(Reason.ParentSelected, selected.Reason);
            Denied(Inherited with { ExactTargetVerified = false }, Reason.TargetMismatch);
            Denied(Inherited with { CurrentSnapshot = false }, Reason.InvalidSnapshot);
            Denied(Inherited with { Mode = Mode.Conflict }, Reason.ConflictingSelection);
            Denied(Inherited with { Mode = default }, Reason.InvalidSnapshot);
            Denied(Inherited with { Mode = (Mode)999 }, Reason.InvalidSnapshot);
            Assert.Equal(Route.None, default(ServiceMandateSelection).Path);
        }

        [Theory]
        [InlineData(Mode.LegacyExact)]
        [InlineData(Mode.DirectOnly)]
        public void Direct_never_falls_back_to_an_active_parent(Mode mode)
        {
            var direct = Inherited with { Mode = mode, Membership = Membership.NotEnrolled };
            foreach (var state in Enum.GetValues<Head>().Where(x => x != Head.Current))
                Denied(direct with { Direct = state }, Reason.ExactRequired);
            foreach (var parent in Enum.GetValues<Head>())
                Assert.Equal(Route.Exact, ServiceMandateSelection.Select(direct with { Direct = Head.Current, Parent = parent }).Path);
        }

        [Fact]
        public void Exclusions_override_both_paths()
        {
            foreach (var mode in new[] { Mode.LegacyExact, Mode.DirectOnly, Mode.Inherit })
            {
                var input = Inherited with { Mode = mode, Direct = mode == Mode.Inherit ? Head.Missing : Head.Current };
                Denied(input with { ServiceExcluded = true }, Reason.Excluded);
                Denied(input with { Mode = Mode.Excluded }, Reason.Excluded);
                Denied(input with { ExactTargetVerified = false }, Reason.TargetMismatch);
                Denied(input with { CurrentSnapshot = false }, Reason.InvalidSnapshot);
            }
        }

        [Fact]
        public void Missing_removed_or_ambiguous_membership_denies_inheritance()
        {
            foreach (var membership in Enum.GetValues<Membership>().Append(default).Where(x => x != Membership.Enrolled))
                Denied(Inherited with { Membership = membership }, Reason.MembershipRequired);
        }

        [Fact]
        public void Revocation_or_competing_direct_head_blocks_inheritance()
        {
            foreach (var state in Enum.GetValues<Head>().Append(default))
            {
                if (state != Head.Missing)
                    Denied(Inherited with { Direct = state }, Reason.DirectHistoryRequiresReview);
                if (state != Head.Current)
                    Denied(Inherited with { Parent = state }, Reason.ParentRequired);
            }
        }

        [Fact]
        public void Mixed_business_preserves_two_direct_and_four_inherited_operations()
        {
            var direct = Inherited with { Mode = Mode.DirectOnly, Direct = Head.Current };
            var operations = Enumerable.Repeat(Inherited, 4).Concat(Enumerable.Repeat(direct, 2)).ToArray();
            var paths = operations.Select(x => ServiceMandateSelection.Select(x).Path).ToArray();
            Assert.Equal(new[] { Route.Tenant, Route.Tenant, Route.Tenant, Route.Tenant, Route.Exact, Route.Exact }, paths);
            Assert.All(operations, x => Denied(x with { ServiceExcluded = true }, Reason.Excluded));
        }
    }
}
