using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.Entities;

public sealed class CatalogEntityTests
{
    private static readonly Guid Id1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Id2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Id3 = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---- Skill ----

    [Fact]
    public void Skill_WithValidArguments_TrimsName()
    {
        var skill = new Skill(Id1, "  Brake & Suspension ");

        skill.Id.ShouldBe(Id1);
        skill.Name.ShouldBe("Brake & Suspension");
    }

    [Fact]
    public void Skill_EmptyId_Throws() =>
        Should.Throw<ArgumentException>(() => new Skill(Guid.Empty, "x"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Skill_BlankName_Throws(string name) =>
        Should.Throw<ArgumentException>(() => new Skill(Id1, name));

    // ---- ServiceType ----

    [Fact]
    public void ServiceType_WithValidArguments_InitializesProperties()
    {
        var type = new ServiceType(Id1, " Oil Change ", 30, Id2, BayType.General);

        type.Name.ShouldBe("Oil Change");
        type.DurationMinutes.ShouldBe(30);
        type.RequiredSkillId.ShouldBe(Id2);
        type.RequiredBayType.ShouldBe(BayType.General);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-15)]
    public void ServiceType_NonPositiveDuration_Throws(int minutes) =>
        Should.Throw<ArgumentException>(() => new ServiceType(Id1, "x", minutes, Id2, BayType.Lift));

    [Fact]
    public void ServiceType_UndefinedBayType_Throws() =>
        Should.Throw<ArgumentException>(() => new ServiceType(Id1, "x", 30, Id2, (BayType)99));

    [Fact]
    public void ServiceType_EmptyIds_Throw()
    {
        Should.Throw<ArgumentException>(() => new ServiceType(Guid.Empty, "x", 30, Id2, BayType.EV));
        Should.Throw<ArgumentException>(() => new ServiceType(Id1, "x", 30, Guid.Empty, BayType.EV));
    }

    [Fact]
    public void ServiceType_BlankName_Throws() =>
        Should.Throw<ArgumentException>(() => new ServiceType(Id1, " ", 30, Id2, BayType.EV));

    // ---- Technician ----

    [Fact]
    public void Technician_WithValidArguments_HasSkillOnlyForHeldSkills()
    {
        var technician = new Technician(Id1, Id2, " Minh ", [Id3], isActive: true);

        technician.Name.ShouldBe("Minh");
        technician.DealershipId.ShouldBe(Id2);
        technician.IsActive.ShouldBeTrue();
        technician.HasSkill(Id3).ShouldBeTrue();
        technician.HasSkill(Id1).ShouldBeFalse();
    }

    [Fact]
    public void Technician_DuplicateSkillIds_AreCollapsed()
    {
        var technician = new Technician(Id1, Id2, "x", [Id3, Id3]);

        technician.SkillIds.Count.ShouldBe(1);
    }

    [Fact]
    public void Technician_NoSkills_IsAllowedButNeverQualified()
    {
        var technician = new Technician(Id1, Id2, "x", []);

        technician.SkillIds.ShouldBeEmpty();
        technician.HasSkill(Id3).ShouldBeFalse();
    }

    [Fact]
    public void Technician_EmptySkillId_Throws() =>
        Should.Throw<ArgumentException>(() => new Technician(Id1, Id2, "x", [Guid.Empty]));

    [Fact]
    public void Technician_EmptyIds_Throw()
    {
        Should.Throw<ArgumentException>(() => new Technician(Guid.Empty, Id2, "x", []));
        Should.Throw<ArgumentException>(() => new Technician(Id1, Guid.Empty, "x", []));
    }

    [Fact]
    public void Technician_BlankName_Throws() =>
        Should.Throw<ArgumentException>(() => new Technician(Id1, Id2, "", []));

    // ---- ServiceBay ----

    [Fact]
    public void ServiceBay_WithValidArguments_InitializesProperties()
    {
        var bay = new ServiceBay(Id1, Id2, " Bay 1 ", BayType.Lift, isActive: false);

        bay.Name.ShouldBe("Bay 1");
        bay.DealershipId.ShouldBe(Id2);
        bay.BayType.ShouldBe(BayType.Lift);
        bay.IsActive.ShouldBeFalse();
    }

    [Fact]
    public void ServiceBay_InvalidInputs_Throw()
    {
        Should.Throw<ArgumentException>(() => new ServiceBay(Guid.Empty, Id2, "x", BayType.EV));
        Should.Throw<ArgumentException>(() => new ServiceBay(Id1, Guid.Empty, "x", BayType.EV));
        Should.Throw<ArgumentException>(() => new ServiceBay(Id1, Id2, " ", BayType.EV));
        Should.Throw<ArgumentException>(() => new ServiceBay(Id1, Id2, "x", (BayType)99));
    }

    // ---- Customer ----

    [Fact]
    public void Customer_WithValidArguments_TrimsFields()
    {
        var customer = new Customer(Id1, " An ", " an@example.com ", " +84 90 000 0001 ");

        customer.Name.ShouldBe("An");
        customer.Email.ShouldBe("an@example.com");
        customer.Phone.ShouldBe("+84 90 000 0001");
    }

    [Theory]
    [InlineData("", "a@b.c", "1")]
    [InlineData("n", " ", "1")]
    [InlineData("n", "a@b.c", "")]
    public void Customer_BlankField_Throws(string name, string email, string phone) =>
        Should.Throw<ArgumentException>(() => new Customer(Id1, name, email, phone));

    [Fact]
    public void Customer_EmptyId_Throws() =>
        Should.Throw<ArgumentException>(() => new Customer(Guid.Empty, "n", "a@b.c", "1"));

    // ---- Vehicle ----

    [Fact]
    public void Vehicle_WithValidArguments_NormalisesVinToUpperCase()
    {
        var vehicle = new Vehicle(Id1, Id2, "  1hgcm82633a004352 ", " Honda ", " Accord ", 2020);

        vehicle.Vin.ShouldBe("1HGCM82633A004352");
        vehicle.Make.ShouldBe("Honda");
        vehicle.Model.ShouldBe("Accord");
        vehicle.CustomerId.ShouldBe(Id2);
        vehicle.Year.ShouldBe(2020);
    }

    [Theory]
    [InlineData("")]
    [InlineData("SHORT")]
    [InlineData("1HGCM82633A0043521")] // 18 chars
    public void Vehicle_VinNot17Chars_Throws(string vin) =>
        Should.Throw<ArgumentException>(() => new Vehicle(Id1, Id2, vin, "Honda", "Accord", 2020));

    [Fact]
    public void Vehicle_OtherInvalidInputs_Throw()
    {
        const string vin = "1HGCM82633A004352";
        Should.Throw<ArgumentException>(() => new Vehicle(Guid.Empty, Id2, vin, "Honda", "Accord", 2020));
        Should.Throw<ArgumentException>(() => new Vehicle(Id1, Guid.Empty, vin, "Honda", "Accord", 2020));
        Should.Throw<ArgumentException>(() => new Vehicle(Id1, Id2, vin, " ", "Accord", 2020));
        Should.Throw<ArgumentException>(() => new Vehicle(Id1, Id2, vin, "Honda", "", 2020));
        Should.Throw<ArgumentException>(() => new Vehicle(Id1, Id2, vin, "Honda", "Accord", 1899));
    }
}
