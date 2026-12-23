using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

public sealed class MockSeedDataTests
{
    private static readonly Guid GeneralServiceSkill = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly IReadOnlyList<Guid> DealershipIds =
        MockSeedData.CreateDealerships().Select(d => d.Id).ToList();

    [Fact]
    public void Seed_HasDocumentedCounts()
    {
        MockSeedData.CreateSkills().Count.ShouldBe(4);
        MockSeedData.CreateServiceTypes().Count.ShouldBe(4);
        MockSeedData.CreateTechnicians().Count.ShouldBe(8);
        MockSeedData.CreateServiceBays().Count.ShouldBe(10);
        MockSeedData.CreateCustomers().Count.ShouldBe(2);
        MockSeedData.CreateVehicles().Count.ShouldBe(3);
    }

    [Fact]
    public void Seed_IdsAreUniqueWithinEachKind()
    {
        AssertUnique(MockSeedData.CreateSkills().Select(x => x.Id));
        AssertUnique(MockSeedData.CreateServiceTypes().Select(x => x.Id));
        AssertUnique(MockSeedData.CreateTechnicians().Select(x => x.Id));
        AssertUnique(MockSeedData.CreateServiceBays().Select(x => x.Id));
        AssertUnique(MockSeedData.CreateCustomers().Select(x => x.Id));
        AssertUnique(MockSeedData.CreateVehicles().Select(x => x.Id));
    }

    [Fact]
    public void Seed_VinsAreUnique() =>
        AssertUnique(MockSeedData.CreateVehicles().Select(v => v.Vin));

    [Fact]
    public void Seed_EveryForeignKeyPointsToASeededRow()
    {
        var skillIds = MockSeedData.CreateSkills().Select(s => s.Id).ToHashSet();
        var customerIds = MockSeedData.CreateCustomers().Select(c => c.Id).ToHashSet();

        MockSeedData.CreateServiceTypes().ShouldAllBe(t => skillIds.Contains(t.RequiredSkillId));
        MockSeedData.CreateTechnicians().ShouldAllBe(t => DealershipIds.Contains(t.DealershipId));
        MockSeedData.CreateTechnicians().ShouldAllBe(t => t.SkillIds.All(skillIds.Contains));
        MockSeedData.CreateServiceBays().ShouldAllBe(b => DealershipIds.Contains(b.DealershipId));
        MockSeedData.CreateVehicles().ShouldAllBe(v => customerIds.Contains(v.CustomerId));
    }

    [Fact]
    public void Seed_EveryServiceTypeCanBeServedAtEveryDealership()
    {
        var technicians = MockSeedData.CreateTechnicians();
        var bays = MockSeedData.CreateServiceBays();

        foreach (var dealershipId in DealershipIds)
        {
            foreach (var serviceType in MockSeedData.CreateServiceTypes())
            {
                technicians
                    .Any(t => t.DealershipId == dealershipId && t.IsActive && t.HasSkill(serviceType.RequiredSkillId))
                    .ShouldBeTrue($"{serviceType.Name} has no technician at {dealershipId}");
                bays
                    .Any(b => b.DealershipId == dealershipId && b.IsActive && b.BayType == serviceType.RequiredBayType)
                    .ShouldBeTrue($"{serviceType.Name} has no bay at {dealershipId}");
            }
        }
    }

    [Fact]
    public void Seed_EveryDealershipHasTwoGeneralServiceTechnicians_SoParallelBookingsCanContend()
    {
        foreach (var dealershipId in DealershipIds)
        {
            MockSeedData.CreateTechnicians()
                .Count(t => t.DealershipId == dealershipId && t.HasSkill(GeneralServiceSkill))
                .ShouldBeGreaterThanOrEqualTo(2);
        }
    }

    [Fact]
    public void Seed_EveryDealershipHasExactlyOneGeneralOnlyTechnician()
    {
        foreach (var dealershipId in DealershipIds)
        {
            var generalOnly = MockSeedData.CreateTechnicians()
                .Where(t => t.DealershipId == dealershipId && t.IsActive && t.SkillIds.SequenceEqual([GeneralServiceSkill]))
                .ToList();

            generalOnly.Count.ShouldBe(1, $"dealership {dealershipId}");
        }
    }

    [Fact]
    public void Seed_EverySpecialistStillHoldsGeneralPlusExactlyOneSpecialty_AndTheOriginalIdsAreUnchanged()
    {
        var originalIds = new[] { "1", "2", "3", "4", "5", "6" }
            .Select(n => Guid.Parse($"66666666-6666-6666-6666-66666666666{n}"))
            .ToList();
        var technicians = MockSeedData.CreateTechnicians();

        foreach (var id in originalIds)
        {
            var technician = technicians.Single(t => t.Id == id);
            technician.SkillIds.Count.ShouldBe(2, $"technician {id}");
            technician.HasSkill(GeneralServiceSkill).ShouldBeTrue($"technician {id}");
        }

        // Per dealership the three specialists cover Brake, Alignment and EV once each.
        foreach (var dealershipId in DealershipIds)
        {
            technicians
                .Where(t => t.DealershipId == dealershipId && originalIds.Contains(t.Id))
                .SelectMany(t => t.SkillIds)
                .Count(skill => skill != GeneralServiceSkill)
                .ShouldBe(3);
            technicians
                .Where(t => t.DealershipId == dealershipId && originalIds.Contains(t.Id))
                .SelectMany(t => t.SkillIds.Where(skill => skill != GeneralServiceSkill))
                .Distinct()
                .Count()
                .ShouldBe(3);
        }
    }

    [Fact]
    public void Seed_TechniciansHold14SkillRowsInTotal()
    {
        MockSeedData.CreateTechnicians().Sum(t => t.SkillIds.Count).ShouldBe(14);
    }

    [Fact]
    public void Seed_ContainsTheIdsUsedInTheHldExampleRequest()
    {
        MockSeedData.CreateCustomers().ShouldContain(c => c.Id == Guid.Parse("22222222-2222-2222-2222-222222222222"));
        MockSeedData.CreateVehicles().ShouldContain(v =>
            v.Id == Guid.Parse("33333333-3333-3333-3333-333333333333")
            && v.CustomerId == Guid.Parse("22222222-2222-2222-2222-222222222222"));
        MockSeedData.CreateServiceTypes().ShouldContain(t => t.Id == Guid.Parse("44444444-4444-4444-4444-444444444444"));
    }

    [Fact]
    public void Seed_EachCall_ReturnsFreshButEqualData()
    {
        var first = MockSeedData.CreateTechnicians();
        var second = MockSeedData.CreateTechnicians();

        first.ShouldNotBeSameAs(second);
        first.Select(t => t.Id).ShouldBe(second.Select(t => t.Id));
    }

    private static void AssertUnique<T>(IEnumerable<T> values)
    {
        var list = values.ToList();
        list.Distinct().Count().ShouldBe(list.Count);
    }
}
