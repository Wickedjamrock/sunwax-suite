using System.Globalization;
using Sunwax.Core.Modules;
using Sunwax.Modules.Finance;
using Sunwax.Modules.Hr;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("10.024", "10.00")]
    [InlineData("10.025", "10.05")]
    [InlineData("10.074", "10.05")]
    [InlineData("10.075", "10.10")]
    public void Rounds_to_5_rappen(string input, string expected) =>
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture),
            Money.Chf_(decimal.Parse(input, CultureInfo.InvariantCulture)).RoundTo5Rappen().Amount);

    [Fact]
    public void Formats_swiss_style() => Assert.Equal("CHF 1'234'567.50", Money.Chf_(1234567.5m).ToString());

    [Fact]
    public void Different_currencies_cannot_be_added() =>
        Assert.Throws<InvalidOperationException>(() => Money.Chf_(1) + new Money(1, "EUR"));
}

public class ModuleRegistryTests
{
    [Fact]
    public void Orders_dependencies_first()
    {
        var reg = new ModuleRegistry([new HrModule(), new FinanceModule()]);
        Assert.Equal(["finance", "hr"], reg.Modules.Select(m => m.Manifest.Id));
    }

    [Fact]
    public void Rejects_missing_dependency() =>
        Assert.Throws<InvalidOperationException>(() => new ModuleRegistry([new HrModule()]));
}

public class ArchitectureTests
{
    [Theory]
    [InlineData(typeof(FinanceModule))]
    [InlineData(typeof(HrModule))]
    public void Modules_reference_only_the_sdk_never_the_core(Type moduleType)
    {
        var refs = moduleType.Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.Contains(typeof(IModule).Assembly.GetName().Name, refs);
        Assert.DoesNotContain("Sunwax.Core", refs);
        Assert.DoesNotContain(refs, r => r!.StartsWith("Sunwax.Modules.", StringComparison.Ordinal) && r != moduleType.Assembly.GetName().Name);
    }
}
