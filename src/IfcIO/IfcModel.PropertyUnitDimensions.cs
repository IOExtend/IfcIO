using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    // Exponent order is length, mass, time, current, temperature, amount of substance, luminous intensity.
    // Named entries follow IfcCorrectDimensions in IFC2X3 TC1 and IFC4 ADD2 TC1. The derived entries
    // use the units documented for the corresponding measures and are used for explicit USERDEFINED units.
    private static int[]? NamedUnitDimensions(string kind, IfcSchema schema) => kind switch
    {
        ".LENGTHUNIT." => [1, 0, 0, 0, 0, 0, 0],
        ".AREAUNIT." => [2, 0, 0, 0, 0, 0, 0],
        ".VOLUMEUNIT." => [3, 0, 0, 0, 0, 0, 0],
        ".MASSUNIT." => [0, 1, 0, 0, 0, 0, 0],
        ".TIMEUNIT." => [0, 0, 1, 0, 0, 0, 0],
        ".ELECTRICCURRENTUNIT." => [0, 0, 0, 1, 0, 0, 0],
        ".THERMODYNAMICTEMPERATUREUNIT." => [0, 0, 0, 0, 1, 0, 0],
        ".AMOUNTOFSUBSTANCEUNIT." => [0, 0, 0, 0, 0, 1, 0],
        ".LUMINOUSINTENSITYUNIT." or ".LUMINOUSFLUXUNIT." => [0, 0, 0, 0, 0, 0, 1],
        ".PLANEANGLEUNIT." or ".SOLIDANGLEUNIT." => [0, 0, 0, 0, 0, 0, 0],
        ".FREQUENCYUNIT." or ".RADIOACTIVITYUNIT." => [0, 0, -1, 0, 0, 0, 0],
        ".ABSORBEDDOSEUNIT." or ".DOSEEQUIVALENTUNIT." => [2, 0, -2, 0, 0, 0, 0],
        ".FORCEUNIT." => [1, 1, -2, 0, 0, 0, 0],
        ".PRESSUREUNIT." => [-1, 1, -2, 0, 0, 0, 0],
        ".ENERGYUNIT." => [2, 1, -2, 0, 0, 0, 0],
        ".POWERUNIT." => [2, 1, -3, 0, 0, 0, 0],
        ".ELECTRICCHARGEUNIT." => [0, 0, 1, 1, 0, 0, 0],
        ".ELECTRICVOLTAGEUNIT." => [2, 1, -3, -1, 0, 0, 0],
        ".ELECTRICCAPACITANCEUNIT." when schema == IfcSchema.Ifc2x3 => [-2, 1, 4, 1, 0, 0, 0],
        ".ELECTRICCAPACITANCEUNIT." => [-2, -1, 4, 2, 0, 0, 0],
        ".ELECTRICRESISTANCEUNIT." => [2, 1, -3, -2, 0, 0, 0],
        ".ELECTRICCONDUCTANCEUNIT." => [-2, -1, 3, 2, 0, 0, 0],
        ".MAGNETICFLUXUNIT." => [2, 1, -2, -1, 0, 0, 0],
        ".MAGNETICFLUXDENSITYUNIT." => [0, 1, -2, -1, 0, 0, 0],
        ".INDUCTANCEUNIT." => [2, 1, -2, -2, 0, 0, 0],
        ".ILLUMINANCEUNIT." => [-2, 0, 0, 0, 0, 0, 1],
        _ => null,
    };

    // IfcDimensionsForSiUnit uses the same dimensions as the paired named unit, except for the IFC2X3 farad.
    private static int[]? SiUnitDimensions(string name, IfcSchema schema) => name switch
    {
        ".FARAD." when schema == IfcSchema.Ifc2x3 => [-2, -1, 4, 1, 0, 0, 0],
        _ => NamedUnitDimensions(name switch
        {
            ".METRE." => ".LENGTHUNIT.",
            ".SQUARE_METRE." => ".AREAUNIT.",
            ".CUBIC_METRE." => ".VOLUMEUNIT.",
            ".GRAM." => ".MASSUNIT.",
            ".SECOND." => ".TIMEUNIT.",
            ".AMPERE." => ".ELECTRICCURRENTUNIT.",
            ".KELVIN." or ".DEGREE_CELSIUS." => ".THERMODYNAMICTEMPERATUREUNIT.",
            ".MOLE." => ".AMOUNTOFSUBSTANCEUNIT.",
            ".CANDELA." => ".LUMINOUSINTENSITYUNIT.",
            ".RADIAN." => ".PLANEANGLEUNIT.",
            ".STERADIAN." => ".SOLIDANGLEUNIT.",
            ".HERTZ." => ".FREQUENCYUNIT.",
            ".NEWTON." => ".FORCEUNIT.",
            ".PASCAL." => ".PRESSUREUNIT.",
            ".JOULE." => ".ENERGYUNIT.",
            ".WATT." => ".POWERUNIT.",
            ".COULOMB." => ".ELECTRICCHARGEUNIT.",
            ".VOLT." => ".ELECTRICVOLTAGEUNIT.",
            ".FARAD." => ".ELECTRICCAPACITANCEUNIT.",
            ".OHM." => ".ELECTRICRESISTANCEUNIT.",
            ".SIEMENS." => ".ELECTRICCONDUCTANCEUNIT.",
            ".WEBER." => ".MAGNETICFLUXUNIT.",
            ".TESLA." => ".MAGNETICFLUXDENSITYUNIT.",
            ".HENRY." => ".INDUCTANCEUNIT.",
            ".LUMEN." => ".LUMINOUSFLUXUNIT.",
            ".LUX." => ".ILLUMINANCEUNIT.",
            ".BECQUEREL." => ".RADIOACTIVITYUNIT.",
            ".GRAY." => ".ABSORBEDDOSEUNIT.",
            ".SIEVERT." => ".DOSEEQUIVALENTUNIT.",
            _ => "",
        }, schema),
    };

    private static int[]? DerivedMeasureDimensions(string kind, IfcSchema schema) => kind switch
    {
        ".ACCELERATIONUNIT." => [1, 0, -2, 0, 0, 0, 0],
        ".ANGULARVELOCITYUNIT." or ".INTEGERCOUNTRATEUNIT." or ".ROTATIONALFREQUENCYUNIT." => [0, 0, -1, 0, 0, 0, 0],
        ".AREADENSITYUNIT." when schema != IfcSchema.Ifc2x3 => [-2, 1, 0, 0, 0, 0, 0],
        ".CURVATUREUNIT." => [-1, 0, 0, 0, 0, 0, 0],
        ".DYNAMICVISCOSITYUNIT." => [-1, 1, -1, 0, 0, 0, 0],
        ".HEATFLUXDENSITYUNIT." => [0, 1, -3, 0, 0, 0, 0],
        ".HEATINGVALUEUNIT." => [2, 0, -2, 0, 0, 0, 0],
        ".IONCONCENTRATIONUNIT." or ".MASSDENSITYUNIT." => [-3, 1, 0, 0, 0, 0, 0],
        ".ISOTHERMALMOISTURECAPACITYUNIT." => [3, -1, 0, 0, 0, 0, 0],
        ".KINEMATICVISCOSITYUNIT." => [2, 0, -1, 0, 0, 0, 0],
        ".LINEARFORCEUNIT." or ".LINEARSTIFFNESSUNIT." => [0, 1, -2, 0, 0, 0, 0],
        ".LINEARMOMENTUNIT." or ".MODULUSOFROTATIONALSUBGRADEREACTIONUNIT." => [1, 1, -2, 0, 0, 0, 0],
        ".LINEARVELOCITYUNIT." => [1, 0, -1, 0, 0, 0, 0],
        ".LUMINOUSINTENSITYDISTRIBUTIONUNIT." or ".COMPOUNDPLANEANGLEUNIT." or ".PHUNIT." => [0, 0, 0, 0, 0, 0, 0],
        ".MASSFLOWRATEUNIT." => [0, 1, -1, 0, 0, 0, 0],
        ".MASSPERLENGTHUNIT." => [-1, 1, 0, 0, 0, 0, 0],
        ".MODULUSOFELASTICITYUNIT." or ".MODULUSOFLINEARSUBGRADEREACTIONUNIT." or ".PLANARFORCEUNIT."
            or ".SHEARMODULUSUNIT." => [-1, 1, -2, 0, 0, 0, 0],
        ".MODULUSOFSUBGRADEREACTIONUNIT." => [-2, 1, -2, 0, 0, 0, 0],
        ".MOISTUREDIFFUSIVITYUNIT." or ".VOLUMETRICFLOWRATEUNIT." => [3, 0, -1, 0, 0, 0, 0],
        ".MOLECULARWEIGHTUNIT." => [0, 1, 0, 0, 0, -1, 0],
        ".MOMENTOFINERTIAUNIT." => [4, 0, 0, 0, 0, 0, 0],
        ".ROTATIONALMASSUNIT." => [2, 1, 0, 0, 0, 0, 0],
        ".ROTATIONALSTIFFNESSUNIT." or ".TORQUEUNIT." => [2, 1, -2, 0, 0, 0, 0],
        ".SECTIONAREAINTEGRALUNIT." => [5, 0, 0, 0, 0, 0, 0],
        ".SECTIONMODULUSUNIT." => [3, 0, 0, 0, 0, 0, 0],
        ".SOUNDPOWERUNIT." or ".SOUNDPRESSUREUNIT." when schema == IfcSchema.Ifc2x3 => [0, 0, 0, 0, 0, 0, 0],
        ".SOUNDPOWERLEVELUNIT." or ".SOUNDPRESSURELEVELUNIT." when schema != IfcSchema.Ifc2x3 => [0, 0, 0, 0, 0, 0, 0],
        ".SOUNDPOWERUNIT." => [2, 1, -3, 0, 0, 0, 0],
        ".SOUNDPRESSUREUNIT." => [-1, 1, -2, 0, 0, 0, 0],
        ".SPECIFICHEATCAPACITYUNIT." => [2, 0, -2, 0, -1, 0, 0],
        ".TEMPERATUREGRADIENTUNIT." => [-1, 0, 0, 0, 1, 0, 0],
        ".TEMPERATURERATEOFCHANGEUNIT." when schema != IfcSchema.Ifc2x3 => [0, 0, -1, 0, 1, 0, 0],
        ".THERMALADMITTANCEUNIT." or ".THERMALTRANSMITTANCEUNIT." => [0, 1, -3, 0, -1, 0, 0],
        ".THERMALCONDUCTANCEUNIT." => [1, 1, -3, 0, -1, 0, 0],
        ".THERMALEXPANSIONCOEFFICIENTUNIT." => [0, 0, 0, 0, -1, 0, 0],
        ".THERMALRESISTANCEUNIT." => [0, -1, 3, 0, 1, 0, 0],
        ".VAPORPERMEABILITYUNIT." => [0, 0, 1, 0, 0, 0, 0],
        ".WARPINGCONSTANTUNIT." => [6, 0, 0, 0, 0, 0, 0],
        ".WARPINGMOMENTUNIT." => [3, 1, -2, 0, 0, 0, 0],
        _ => null,
    };
}
