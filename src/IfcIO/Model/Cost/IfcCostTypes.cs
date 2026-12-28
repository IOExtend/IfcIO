using System.Globalization;

namespace IfcIO.Model.Cost;

/// <summary>
/// Predefined classification for cost schedules conforming to buildingSMART standard IFCCOSTSCHEDULETYPEENUM.
/// </summary>
public enum IfcCostScheduleType
{
    Budget,
    CostPlan,
    Estimate,
    Tender,
    Actual,
    Valuation,
    Pricing,
    UserDefined,
    NotDefined,
    ScheduleOfRates,
    PricedBillOfQuantities,
    UnpricedBillOfQuantities,
}

/// <summary>
/// A monetary or rate value associated with a cost item.
/// Conforms to buildingSMART standard IFCAPPLIEDVALUE.
/// </summary>
public sealed class IfcCostValue
{
    public string? Name { get; set; }

    /// <summary>Cost category (e.g. Material, Labor, Equipment, Subcontractor, Overhead, Profit).</summary>
    public string? Category { get; set; }

    /// <summary>The numeric cost amount.</summary>
    public double Amount { get; set; }

    /// <summary>Currency code (e.g. USD, EUR, GBP, JPY).</summary>
    public string Currency { get; set; } = "USD";

    /// <summary>Measurement unit basis (e.g. "m", "m2", "m3", "kg", "hour", "unit").</summary>
    public string? UnitBasis { get; set; }

    // The amount of UnitBasis an imported IFC4 value is priced for, written back as its unit basis
    internal double? Ifc4BasisQuantity { get; set; }
    internal bool Ifc4ContextCountBasis { get; set; }
    // The named unit of UnitBasis, such as a panel length, when it has no conversion to metres, kilograms or seconds
    internal Ifc2x3PhysicalContextUnit? Ifc2x3NamedBasisUnit { get; set; }
    internal bool Ifc4ListedQuoteRequired { get; set; }
    internal IfcModel.ListedCostQuote? Ifc4ListedQuote { get; set; }

    // Set for a value read in a schedule of rates with a unit basis and no quantity to price: a rate, not a charge
    internal bool IsCatalogueRate { get; set; }

    internal bool IsBilled => !IsCatalogueRate;
    // The dates an imported IFC4 value applies from and is fixed until, written back with it
    internal string? Ifc4ApplicableDate { get; set; }
    internal string? Ifc4FixedUntilDate { get; set; }
    internal string? Ifc4Condition { get; set; }
    internal (string Label, double Quantity, bool ContextCount, double Amount, double Extended, string? PhysicalMeasure)? Ifc2x3BilledBasis { get; set; }
    internal (string Label, string Measure, IfcModel.SourceCostUnit Unit, double Amount, double Extended)? Ifc2x3ExactBilledBasis { get; set; }
    internal Ifc2x3DateSelect? Ifc2x3ApplicableDate { get; set; }
    internal Ifc2x3DateSelect? Ifc2x3FixedUntilDate { get; set; }
    internal string? Ifc2x3Condition { get; set; }

    public IfcCostValue() { }

    public IfcCostValue(double amount, string currency = "USD", string? category = null, string? name = null)
    {
        Amount = amount;
        Currency = currency;
        Category = category;
        Name = name;
    }
}

internal sealed record Ifc2x3PhysicalContextUnit(string Name, string QuantityType, string UnitType, string Dimensions, string Measure);

/// <summary>
/// An individual cost line item or cost breakdown structure node within a cost schedule.
/// Conforms to buildingSMART standard IFCCOSTITEM.
/// </summary>
public sealed class IfcCostItem
{
    public string GlobalId { get; set; } = Core.IfcGuid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Cost Breakdown Structure (CBS) code or MasterFormat / UniFormat code (e.g. "03.30.00").</summary>
    public string? CostCode { get; set; }

    /// <summary>Unit rate per quantity unit (e.g. $150 per m3 of concrete).</summary>
    public double? UnitRate
    {
        get => _unitRate;
        set
        {
            _unitRate = value;
            Ifc4RateInformational = false;
        }
    }

    private double? _unitRate;

    // Set when the unit rate was read from IfcIO's property set, where it does not bill the item; a rate the caller
    // sets afterwards is billed like one of a new item
    internal bool Ifc4RateInformational { get; set; }

    // Native price behind the per-unit projection, when the item had no takeoff.
    internal (double Amount, double BasisQuantity, double Rate, string Label, string? Description)? Ifc4StandaloneQuote { get; set; }

    // Whether the unit rate times the quantity is billed when the item has no cost values: always for an item built in
    // the model, and for one read from IFC4 when the rate was billed there or set since
    internal bool UnitRateBilled => !Ifc4BillsOwnValues || Ifc4RateBilled || !Ifc4RateInformational;

    /// <summary>Explicit currency of the unit rate. Null, empty, or whitespace uses the owning schedule's currency.</summary>
    public string? UnitRateCurrency { get; set; }

    internal string? ExplicitRateCurrency => string.IsNullOrWhiteSpace(UnitRateCurrency) ? null : UnitRateCurrency;

    /// <summary>Total quantified volume, area, length, or count.</summary>
    public double? Quantity { get; set; }

    /// <summary>Measurement unit string (e.g. "m3", "m2", "m", "pcs", "kg").</summary>
    public string? UnitBasis { get; set; }

    /// <summary>Discrete applied values and cost components (Labor, Material, etc.).</summary>
    public List<IfcCostValue> CostValues { get; } = [];

    // Each IFC4 roll-up is a separate value: * sums the sub-items, another category their values of that category.
    internal List<(string? Name, string? Description, string Category, string? ApplicableDate, string? FixedUntilDate, string? Condition)> Ifc4Rollups { get; } = [];
    internal string? Ifc4QuantityDescription { get; set; }
    internal (string Kind, string UnitType, string Name, string Dimensions)? Ifc4QuantityContextUnit { get; set; }
    internal IfcModel.SourceCostQuantities? Ifc4SourceQuantities { get; set; }
    internal bool Ifc4UnsupportedQuantityUnits { get; set; }
    internal string? Ifc2x3QuantityDescription { get; set; }
    internal IfcModel.SourceCostQuantities? Ifc2x3SourceQuantities { get; set; }
    internal bool Ifc2x3IncompatibleQuantityUnits { get; set; }
    internal bool Ifc2x3UnrepresentableQuantity { get; set; }
    internal string? Ifc2x3QuantityContextUnit { get; set; }
    internal Ifc2x3PhysicalContextUnit? Ifc2x3PhysicalQuantityUnit { get; set; }
    // The quantity and unit an imported IFC2X3 value was extended for; its original amount and basis are written back
    // only while the item still has them
    internal (double? Quantity, string? UnitBasis)? Ifc2x3PricedQuantity { get; set; }
    // A context-unit rate keeps its original denominator and amount when exposed per unit as UnitRate.
    internal (string Unit, double Denominator, double Amount, double NormalizedRate, string? PhysicalMeasure)? Ifc2x3ContextRate { get; set; }
    // The imported direct quantity extends roll-ups and unbased local values in its original numeric unit.
    internal (double Raw, double Canonical)? Ifc4DirectRollupQuantity { get; set; }

    internal double? DirectRollupQuantity => Ifc4DirectRollupQuantity is { } source && Quantity is double quantity
        ? quantity == source.Canonical ? source.Raw
            : source.Canonical != 0 ? quantity * (source.Raw / source.Canonical) : quantity
        : null;

    /// <summary>Hierarchical sub-cost items subordinate to this cost node.</summary>
    public List<IfcCostItem> SubCostItems { get; } = [];

    /// <summary>Building elements assigned to this cost item via IFCRELASSIGNSTOCONTROL.</summary>
    public List<IfcElement> AssignedElements { get; } = [];

    /// <summary>Physical quantities linked to this cost item for automated rate-based takeoffs.</summary>
    public List<IfcPhysicalQuantity> AssignedQuantities { get; } = [];

    public IfcCostItem() { }

    public IfcCostItem(string name, string? costCode = null, double? unitRate = null, double? quantity = null, string? unitBasis = null)
    {
        Name = name;
        CostCode = costCode;
        UnitRate = unitRate;
        Quantity = quantity;
        UnitBasis = unitBasis;
    }

    /// <summary>
    /// Gets the billed total cost for this item, or NaN if it combines different currencies.
    /// </summary>
    public double TotalCost => Summarize(BilledAmounts(null), null, out _);

    /// <summary>Gets the billed total and its currency, using the given currency for rates without an explicit unit.
    /// Returns NaN and a null currency for a mixed-currency total.</summary>
    public double GetTotalCost(string defaultCurrency, out string? currency) =>
        Summarize(BilledAmounts(defaultCurrency), defaultCurrency, out currency);

    // Set when an item read from IFC4 has its unit rate as a value listed with its quantities
    internal bool Ifc4RateBilled { get; set; }

    // Set for an item read from IFC4, whose total is its own values plus what a roll-up value adds of its sub-items;
    // an item built in the model with sub-items totals them instead.
    internal bool Ifc4BillsOwnValues { get; set; }

    // Use the same contributions for amounts and currencies; filtered and informational values do not contribute.
    internal IEnumerable<(double Amount, string? Currency)> BilledAmounts(string? defaultCurrency) =>
        BilledAmounts(defaultCurrency, new());

    internal IEnumerable<(double Amount, string? Currency)> BilledAmounts(string? defaultCurrency,
        Dictionary<(IfcCostItem, string), Dictionary<string, double>> subtotals, string category = "*") =>
        BilledSubtotal(defaultCurrency, subtotals, category)
            .Select(sum => (sum.Value, sum.Key.Length == 0 ? null : sum.Key));

    // Memoize by filter so overlapping roll-ups cannot repeatedly expand the same descendants.
    private Dictionary<string, double> BilledSubtotal(string? defaultCurrency,
        Dictionary<(IfcCostItem, string), Dictionary<string, double>> subtotals, string category)
    {
        if (subtotals.TryGetValue((this, category), out var cached)) return cached;
        var amounts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        void Add(double amount, string? currency)
        {
            currency ??= "";
            amounts[currency] = amounts.GetValueOrDefault(currency) + amount;
        }

        if (!Ifc4BillsOwnValues && SubCostItems.Count > 0)
        {
            foreach (var sub in SubCostItems)
                foreach (var (currency, amount) in sub.BilledSubtotal(defaultCurrency, subtotals, category)) Add(amount, currency);
        }
        else if (CostValues.Count > 0)
        {
            foreach (var value in CostValues)
                if (value.IsBilled && (category == "*" || value.Category == category)) Add(value.Amount, value.Currency);
        }
        else if (category is "*" or "UnitRate" && UnitRate is double rate && Quantity is double quantity && UnitRateBilled)
        {
            Add(rate * quantity, ExplicitRateCurrency ?? defaultCurrency);
        }

        double multiplier = DirectRollupQuantity ?? 1.0;
        if (multiplier != 0)
        {
            foreach (var rollup in Ifc4Rollups)
            {
                if (category != "*" && rollup.Category != "*" && rollup.Category != category) continue;
                string filter = rollup.Category == "*" ? category : rollup.Category;
                foreach (var sub in SubCostItems)
                    foreach (var (currency, amount) in sub.BilledSubtotal(defaultCurrency, subtotals, filter))
                        Add(multiplier * amount, currency);
            }
        }
        subtotals.Add((this, category), amounts);
        return amounts;
    }

    internal static double Summarize(IEnumerable<(double Amount, string? Currency)> amounts, string? defaultCurrency,
        out string? currency)
    {
        currency = null;
        double total = 0;
        foreach (var (amount, unit) in amounts)
        {
            if (currency is not null && unit is not null && !currency.Equals(unit, StringComparison.OrdinalIgnoreCase))
            {
                currency = null;
                return double.NaN;
            }
            currency ??= unit;
            total += amount;
        }
        currency ??= defaultCurrency;
        return total;
    }

    /// <summary>Adds a nested sub-cost item to this node.</summary>
    public IfcCostItem AddSubItem(string name, string? costCode = null, double? unitRate = null, double? quantity = null, string? unitBasis = null)
    {
        var subItem = new IfcCostItem(name, costCode, unitRate, quantity, unitBasis);
        SubCostItems.Add(subItem);
        return subItem;
    }

    /// <summary>Adds a discrete cost value breakdown component.</summary>
    public void AddCostValue(double amount, string currency = "USD", string? category = null, string? name = null)
    {
        CostValues.Add(new IfcCostValue(amount, currency, category, name));
    }

    /// <summary>Assigns an element to this cost item.</summary>
    public void AssignElement(IfcElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!AssignedElements.Contains(element))
        {
            AssignedElements.Add(element);
        }
    }

    /// <summary>Assigns a physical quantity to this cost item.</summary>
    public void AssignQuantity(IfcPhysicalQuantity quantity)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        if (!AssignedQuantities.Contains(quantity))
        {
            AssignedQuantities.Add(quantity);
        }
    }
}

/// <summary>
/// A collection of cost items representing a budget, estimate, or cost plan.
/// Conforms to buildingSMART standard IFCCOSTSCHEDULE.
/// </summary>
public sealed class IfcCostSchedule
{
    internal string? Ifc2x3Identification { get; set; }
    internal (Ifc2x3DateSelect? Source, bool Retained) Ifc2x3Update { get; set; }
    public string GlobalId { get; set; } = Core.IfcGuid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public IfcCostScheduleType ScheduleType { get; set; } = IfcCostScheduleType.CostPlan;
    /// <summary>IFC4 object type label, which also names a user-defined schedule classification.</summary>
    public string? ObjectType { get; set; }
    public string? Status { get; set; }
    public string Currency { get; set; } = "USD";
    private DateTime _updateDate = DateTime.UtcNow;
    public DateTime UpdateDate
    {
        get => _updateDate;
        set
        {
            _updateDate = value;
            Ifc2x3Update = default;
        }
    }

    /// <summary>Top-level root cost items in the Cost Breakdown Structure (CBS).</summary>
    public List<IfcCostItem> RootCostItems { get; } = [];

    public IfcCostSchedule() { }

    public IfcCostSchedule(string name, string currency = "USD", IfcCostScheduleType type = IfcCostScheduleType.CostPlan)
    {
        Name = name;
        Currency = currency;
        ScheduleType = type;
    }

    /// <summary>Enumerates all cost items across the hierarchical CBS tree.</summary>
    public IEnumerable<IfcCostItem> AllCostItems
    {
        get
        {
            // Pushed last first, so the root items come out in their own order, as their sub-items do
            var stack = new Stack<IfcCostItem>(Enumerable.Reverse(RootCostItems));
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                yield return current;
                for (int i = current.SubCostItems.Count - 1; i >= 0; i--)
                {
                    stack.Push(current.SubCostItems[i]);
                }
            }
        }
    }

    /// <summary>Adds a top-level cost item to the schedule.</summary>
    public IfcCostItem AddCostItem(string name, string? costCode = null, double? unitRate = null, double? quantity = null, string? unitBasis = null)
    {
        var item = new IfcCostItem(name, costCode, unitRate, quantity, unitBasis);
        RootCostItems.Add(item);
        return item;
    }

    /// <summary>Calculates the grand total of all root cost items, or NaN if it combines different currencies.</summary>
    public double GetTotalCost() => GetTotalCost(out _);

    /// <summary>Calculates the grand total and its billed currency, or NaN and null for a mixed-currency total.</summary>
    public double GetTotalCost(out string? currency) => IfcCostItem.Summarize(BilledAmounts(), Currency, out currency);

    internal IEnumerable<(double Amount, string? Currency)> BilledAmounts()
    {
        var subtotals = new Dictionary<(IfcCostItem, string), Dictionary<string, double>>();
        return RootCostItems.SelectMany(item => item.BilledAmounts(Currency, subtotals));
    }

    /// <summary>Finds a cost item by its CBS cost code or name.</summary>
    public IfcCostItem? FindItem(string codeOrName)
    {
        ArgumentNullException.ThrowIfNull(codeOrName);
        return AllCostItems.FirstOrDefault(item =>
            string.Equals(item.CostCode, codeOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, codeOrName, StringComparison.OrdinalIgnoreCase));
    }
}
