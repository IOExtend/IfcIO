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

    // Set for a value read in a schedule of rates with a unit basis and no quantity to price: a rate, not a charge
    internal bool IsCatalogueRate { get; set; }

    internal bool IsBilled => !IsCatalogueRate;

    public IfcCostValue() { }

    public IfcCostValue(double amount, string currency = "USD", string? category = null, string? name = null)
    {
        Amount = amount;
        Currency = currency;
        Category = category;
        Name = name;
    }
}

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
    public double? UnitRate { get; set; }

    /// <summary>Explicit currency of the unit rate, or null to use the owning schedule's currency.</summary>
    public string? UnitRateCurrency { get; set; }

    /// <summary>Total quantified volume, area, length, or count.</summary>
    public double? Quantity { get; set; }

    /// <summary>Measurement unit string (e.g. "m3", "m2", "m", "pcs", "kg").</summary>
    public string? UnitBasis { get; set; }

    /// <summary>Discrete applied values and cost components (Labor, Material, etc.).</summary>
    public List<IfcCostValue> CostValues { get; } = [];

    // The category of an IFC4 roll-up, which has no amount of its own even when the item has no children: * sums the
    // sub-items, another category the sub-items' values of that category.
    internal string? Ifc4RollupCategory { get; set; }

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
    /// Gets the calculated total cost for this item, either explicitly via cost values, computed from UnitRate * Quantity, or aggregated from sub-items.
    /// </summary>
    public double TotalCost
    {
        get
        {
            if (SubCostItems.Count > 0 && !Ifc4BillsOwnValues)
            {
                return Ifc4RollupCategory is { } category && category != "*"
                    ? SubCostItems.Sum(item => item.CategoryTotal(category))
                    : SubCostItems.Sum(item => item.TotalCost);
            }

            // An IFC4 item bills its own values, and adds its sub-items only through a roll-up
            double rolledUp = SubCostItems.Count == 0 || Ifc4RollupCategory is not { } rollup ? 0.0
                : rollup == "*" ? SubCostItems.Sum(item => item.TotalCost)
                : SubCostItems.Sum(item => item.CategoryTotal(rollup));
            return rolledUp + OwnCost;
        }
    }

    // A rate that IFC4 gave as a value times the quantities is billed; on an item with sub-items, one kept only in
    // IfcIO's property set is not
    private double OwnCost => CostValues.Count > 0 ? CostValues.Where(v => v.IsBilled).Sum(v => v.Amount)
        : UnitRate.HasValue && Quantity.HasValue && (SubCostItems.Count == 0 || Ifc4RateBilled) ? UnitRate.Value * Quantity.Value : 0.0;

    // Set when an item read from IFC4 has its unit rate as a value listed with its quantities
    internal bool Ifc4RateBilled { get; set; }

    // Set for an item read from IFC4, whose total is its own values plus what a roll-up value adds of its sub-items;
    // an item built in the model with sub-items totals them instead.
    internal bool Ifc4BillsOwnValues { get; set; }

    // The part of this item's cost in one category: its own values of that category, and its sub-items' parts where
    // the item rolls up that category, every category, or, built in the model, its sub-items
    internal double CategoryTotal(string category)
    {
        double own = SubCostItems.Count > 0 && !Ifc4BillsOwnValues ? 0.0
            : CostValues.Count > 0 ? CostValues.Where(v => v.IsBilled && string.Equals(v.Category, category, StringComparison.Ordinal)).Sum(v => v.Amount)
            : category == "UnitRate" && UnitRate.HasValue && Quantity.HasValue && (SubCostItems.Count == 0 || Ifc4RateBilled)
                ? UnitRate.Value * Quantity.Value : 0.0;
        bool rollsUp = SubCostItems.Count > 0 && (Ifc4RollupCategory == "*" || Ifc4RollupCategory == category ||
            Ifc4RollupCategory is null && !Ifc4BillsOwnValues);
        return own + (rollsUp ? SubCostItems.Sum(item => item.CategoryTotal(category)) : 0.0);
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
    public string GlobalId { get; set; } = Core.IfcGuid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public IfcCostScheduleType ScheduleType { get; set; } = IfcCostScheduleType.CostPlan;
    /// <summary>IFC4 object type label, which also names a user-defined schedule classification.</summary>
    public string? ObjectType { get; set; }
    public string? Status { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime UpdateDate { get; set; } = DateTime.UtcNow;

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

    /// <summary>Calculates the grand total cost of all root cost items in the schedule.</summary>
    public double GetTotalCost() => RootCostItems.Sum(item => item.TotalCost);

    /// <summary>Finds a cost item by its CBS cost code or name.</summary>
    public IfcCostItem? FindItem(string codeOrName)
    {
        ArgumentNullException.ThrowIfNull(codeOrName);
        return AllCostItems.FirstOrDefault(item =>
            string.Equals(item.CostCode, codeOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, codeOrName, StringComparison.OrdinalIgnoreCase));
    }
}
