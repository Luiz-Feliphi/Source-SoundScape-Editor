namespace SoundscapeTool.Preview;

/// <summary>Where one <c>env_soundscape</c> position (<c>position0</c>…<c>position7</c>) is relative to the listener.</summary>
/// <param name="Available">Whether the map defines this position (the engine's <c>localBits</c>); sounds at unavailable positions are not played.</param>
/// <param name="Distance">Distance in game units (1 unit = 1 inch).</param>
/// <param name="Azimuth">Direction in degrees: 0 = front, 90 = right, -90 = left, 180 = behind.</param>
public readonly record struct PositionSlot(bool Available, double Distance, double Azimuth);

/// <summary>
/// The listening situation for the rule simulation. In a map this comes from the <c>env_soundscape</c> entity;
/// the presets reproduce situations the engine can actually be in.
/// </summary>
public sealed class ListenerSetup
{
    /// <summary>Radius of <c>position random</c> sounds and default radius of the <c>playsoundscape</c> command (<c>DEFAULT_SOUND_RADIUS</c>).</summary>
    public const double DefaultSoundRadius = 36;

    public const int MaxPositions = 8;

    private ListenerSetup(string name, PositionSlot[] slots, bool spatialize)
    {
        Name = name;
        Slots = slots;
        Spatialize = spatialize;
    }

    public string Name { get; }

    public IReadOnlyList<PositionSlot> Slots { get; }

    /// <summary>Where the listener stands in the map, for sounds given as a world point (<c>origin</c>, <c>ambientoriginoverride</c>).</summary>
    public System.Numerics.Vector3 Origin { get; private init; }

    /// <summary>Which way the listener faces, in degrees (Source yaw: 0 = +X, 90 = +Y).</summary>
    public double Yaw { get; private init; }

    /// <summary>The same setup with the listener at another place in the map.</summary>
    public ListenerSetup At(System.Numerics.Vector3 origin, double yaw) =>
        new(Name, Slots.ToArray(), Spatialize) { Origin = origin, Yaw = yaw };

    /// <summary>Distance and direction of a world point from the listener (Source axes: X forward at yaw 0, Y left, Z up).</summary>
    public PositionSlot Place(System.Numerics.Vector3 point)
    {
        var d = point - Origin;
        double yaw = Yaw * Math.PI / 180;
        double forward = (d.X * Math.Cos(yaw)) + (d.Y * Math.Sin(yaw));
        double right = (d.X * Math.Sin(yaw)) - (d.Y * Math.Cos(yaw));
        return new PositionSlot(true, d.Length(), Math.Atan2(right, forward) * 180 / Math.PI);
    }

    /// <summary>The inverse of <see cref="Place"/>: the world point at a slot's distance and direction (slots lie at eye height).</summary>
    public System.Numerics.Vector3 Unplace(PositionSlot slot)
    {
        double yaw = Yaw * Math.PI / 180;
        double az = slot.Azimuth * Math.PI / 180;
        double forward = slot.Distance * Math.Cos(az);
        double right = slot.Distance * Math.Sin(az);
        return Origin + new System.Numerics.Vector3(
            (float)((forward * Math.Cos(yaw)) + (right * Math.Sin(yaw))),
            (float)((forward * Math.Sin(yaw)) - (right * Math.Cos(yaw))),
            0);
    }

    /// <summary>
    /// When false, positioned sounds are played like ambient ones (no distance or direction).
    /// Availability of positions still applies.
    /// </summary>
    public bool Spatialize { get; }

    /// <summary>
    /// What the console command <c>playsoundscape &lt;name&gt; [radius]</c> does (<c>C_SoundscapeSystem::Update</c>):
    /// positions 0–3 at the corners of a box of half-size <paramref name="radius"/>, but only 0–2 enabled (<c>localBits = 7</c>).
    /// </summary>
    public static ListenerSetup ConsoleCommand(double radius = DefaultSoundRadius)
    {
        double d = radius * Math.Sqrt(2);
        var slots = new PositionSlot[MaxPositions];
        slots[0] = new PositionSlot(true, d, -45);   // forward - right
        slots[1] = new PositionSlot(true, d, 45);    // forward + right
        slots[2] = new PositionSlot(true, d, -135);  // -forward - right
        slots[3] = new PositionSlot(false, d, 135);  // set, but bit 3 is not in localBits
        return new ListenerSetup($"playsoundscape (radius {radius:0.#})", slots, spatialize: true);
    }

    /// <summary>Every position defined, spread around the listener at <paramref name="distance"/> units.</summary>
    public static ListenerSetup AllPositions(double distance = 128)
    {
        var slots = new PositionSlot[MaxPositions];
        for (int i = 0; i < MaxPositions; i++)
        {
            slots[i] = new PositionSlot(true, distance, (i * 45) - 180);
        }

        return new ListenerSetup($"All 8 positions at {distance:0} units", slots, spatialize: true);
    }

    /// <summary>Only one position defined (the others are missing from the map), in front at <paramref name="distance"/>.</summary>
    public static ListenerSetup OnlyPosition(int index, double distance = 128)
    {
        var slots = new PositionSlot[MaxPositions];
        if (index >= 0 && index < MaxPositions)
        {
            slots[index] = new PositionSlot(true, distance, 0);
        }

        return new ListenerSetup($"Only position {index}", slots, spatialize: true);
    }

    /// <summary>No positions defined: every positioned sound is suppressed, only ambient sounds play.</summary>
    public static ListenerSetup NoPositions() => new("No positions (ambient only)", new PositionSlot[MaxPositions], spatialize: true);

    /// <summary>All positions available and every sound centred and unattenuated ("Everywhere").</summary>
    public static ListenerSetup Flat()
    {
        var slots = new PositionSlot[MaxPositions];
        for (int i = 0; i < MaxPositions; i++)
        {
            slots[i] = new PositionSlot(true, 0, 0);
        }

        return new ListenerSetup("Everywhere, not spatialised", slots, spatialize: false);
    }

    public static ListenerSetup Custom(string name, IEnumerable<PositionSlot> slots, bool spatialize = true) =>
        new(name, slots.Take(MaxPositions).Concat(Enumerable.Repeat(default(PositionSlot), MaxPositions)).Take(MaxPositions).ToArray(), spatialize);

    /// <summary>
    /// True when <paramref name="other"/> differs only in where its positions are (distance, direction), not in which
    /// positions exist or whether sounds are spatialised. A running preview can then adopt it without starting over.
    /// </summary>
    public bool SameLayoutAs(ListenerSetup other)
    {
        if (Spatialize != other.Spatialize)
        {
            return false;
        }

        for (int i = 0; i < MaxPositions; i++)
        {
            if (IsAvailable(i) != other.IsAvailable(i))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The engine plays a positioned sound only if its index is ≤ 31 and its bit is set.</summary>
    public bool IsAvailable(int index) => index >= 0 && index < Slots.Count && Slots[index].Available;
}
