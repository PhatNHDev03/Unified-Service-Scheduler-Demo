using Keyloop.Scheduler.Domain.Services;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.Services;

public sealed class TechnicianSelectionStrategyTests
{
    private static readonly Guid A = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private static readonly Guid C = Guid.Parse("a0000000-0000-0000-0000-000000000003");

    private readonly ITechnicianSelectionStrategy _strategy = new SpecialistLastTechnicianSelectionStrategy();

    [Fact]
    public void Choose_PicksTheTechnicianWithTheFewestAppointmentsThatDay()
    {
        var chosen = _strategy.Choose([new(A, 3, 2), new(B, 1, 2), new(C, 2, 2)]);

        chosen.ShouldBe(B);
    }

    [Fact]
    public void Choose_OnTie_PicksTheLowestId()
    {
        var chosen = _strategy.Choose([new(C, 1, 2), new(B, 1, 2), new(A, 4, 2)]);

        chosen.ShouldBe(B);
    }

    [Fact]
    public void Choose_IsIndependentOfInputOrder()
    {
        var first = _strategy.Choose([new(A, 1, 2), new(B, 1, 2), new(C, 1, 2)]);
        var second = _strategy.Choose([new(C, 1, 2), new(B, 1, 2), new(A, 1, 2)]);

        first.ShouldBe(A);
        second.ShouldBe(A);
    }

    [Fact]
    public void Choose_UsesUnsignedBigEndianUuidOrderForTheTieBreak()
    {
        // As signed Guid.CompareTo would order these the other way round; PostgreSQL's ORDER BY id agrees with RFC order.
        var low = Guid.Parse("00000000-0000-0000-0000-000000000009");
        var high = Guid.Parse("80000000-0000-0000-0000-000000000000");

        _strategy.Choose([new(high, 0, 2), new(low, 0, 2)]).ShouldBe(low);
    }

    [Fact]
    public void Choose_WithNoCandidates_Throws()
    {
        Should.Throw<ArgumentException>(() => _strategy.Choose([]));
    }

    [Fact]
    public void Choose_EqualLoad_PicksTheTechnicianWithTheFewestSkills()
    {
        // C holds one skill, A and B two: C wins although it has the highest id.
        var chosen = _strategy.Choose([new(A, 1, 2), new(B, 1, 2), new(C, 1, 1)]);

        chosen.ShouldBe(C);
    }

    [Fact]
    public void Choose_LoadBeatsSkillCount_ALessBusySpecialistIsPreferredToABusierGeneralist()
    {
        // The HLD fairness rule stays first: the one-skill technician already has more work that day.
        var chosen = _strategy.Choose([new(A, 2, 1), new(B, 1, 3)]);

        chosen.ShouldBe(B);
    }

    [Fact]
    public void Choose_EqualLoadAndSkills_PicksTheLowestId()
    {
        var chosen = _strategy.Choose([new(C, 1, 1), new(B, 1, 1), new(A, 1, 2)]);

        chosen.ShouldBe(B);
    }

    [Fact]
    public void Choose_FewestSkillsIsIndependentOfInputOrder()
    {
        var first = _strategy.Choose([new(A, 0, 2), new(B, 0, 2), new(C, 0, 1)]);
        var second = _strategy.Choose([new(C, 0, 1), new(B, 0, 2), new(A, 0, 2)]);

        first.ShouldBe(C);
        second.ShouldBe(C);
    }

    [Fact]
    public void Choose_SingleCandidate_ReturnsThatTechnician()
    {
        _strategy.Choose([new(B, 5, 4)]).ShouldBe(B);
    }
}
