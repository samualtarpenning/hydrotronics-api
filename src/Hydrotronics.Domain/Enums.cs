namespace Hydrotronics.Domain;

public enum DeviceRole
{
    SensorNode = 1,
    RelayNode = 2,
    Combined = 3
}

public enum DeviceStatus
{
    Unknown = 0,
    Online = 1,
    Offline = 2
}

public enum SensorMetric
{
    Temperature = 1,
    Humidity = 2,
    Ph = 3,
    AirQuality = 4,
    VocIndex = 5,
    Co2 = 6,
    Ec = 7,
    DissolvedOxygen = 8,
    SolutionTemperature = 9,
    SubstrateTemperature = 10,
    ReservoirLevel = 11,
    FlowRate = 12,
    Vpd = 13,
    Ppfd = 14,
    DrainEc = 15
}

/// <summary>
/// How a sensor is attached. The current node is a DHT11. Later parts (Atlas EZO, SHT45, SCD41, DS18B20, GPIO flow/level) use the other values.
/// </summary>
public enum SensorInterface
{
    Unknown = 0,
    Dht11 = 1,
    Dht22 = 2,
    Sht31 = 3,
    Sht45 = 4,
    Analog = 5,
    I2c = 6,
    Uart = 7,
    OneWire = 8,
    GpioDigital = 9,
    GpioPulse = 10,
    Derived = 11
}

public enum ActuatorKind
{
    Light = 1,
    Pump = 2,
    Fan = 3,
    Exhaust = 4
}

public enum ReadingSource
{
    Poll = 1,
    Push = 2,
    Derived = 3
}

public enum ReadingQuality
{
    Valid = 1,
    SensorFault = 2,
    Derived = 3
}

public enum CommandSource
{
    None = 0,
    Automation = 1,
    Schedule = 2,
    Cycle = 3,
    OneShot = 4,
    ManualOverride = 5,
    Interlock = 6,
    FailSafe = 7,
    SafeOff = 8,
    TimerRule = 9
}

public enum ComparisonOperator
{
    GreaterThan = 1,
    GreaterThanOrEqual = 2,
    LessThan = 3,
    LessThanOrEqual = 4
}

[Flags]
public enum Weekday
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64,
    All = Sunday | Monday | Tuesday | Wednesday | Thursday | Friday | Saturday
}

public enum DayPhase
{
    Any = 0,
    Day = 1,
    Night = 2
}

public enum InterlockKind
{
    DeviceOffline = 1,
    MetricThreshold = 2,
    MaxRunTime = 3
}

public enum AlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
    SensorFault = 3,
    Maintenance = 4
}

public enum AlertCategory
{
    Crop = 1,
    SensorFault = 2,
    Device = 3,
    Actuator = 4,
    Interlock = 5,
    Maintenance = 6
}

public enum LatchState
{
    Cleared = 0,
    Tripped = 1,
    Clearing = 2
}

public enum CultivarType
{
    DayNeutral = 1,
    JuneBearing = 2
}

public enum ThresholdAnchor
{
    Absolute = 0,
    RangeHigh = 1,
    RangeLow = 2,
    WarningHigh = 3,
    WarningLow = 4,
    Target = 5,
    CriticalHigh = 6,
    CriticalLow = 7
}
