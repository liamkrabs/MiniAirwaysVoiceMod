using System;
using System.Reflection;
using MiniAirwaysVoiceMod.Core;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Game;

// Optional bridge. Use the same point-release handler and wheel actions as the
// installed realism mod. A classic flight must never create a pending order.
internal static class RealisticFlightInput
{
    const BindingFlags Member = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static Func<bool> enabled, canFly;
    static Func<Aircraft, bool> pending;
    static Type orders;
    static FieldInfo route, heading, waypoint;
    static Adjustment altitude, speed;

    internal static void Bind(Assembly assembly, Type api)
    {
        Type Find(string name) => assembly.GetType("MiniRealisticAirways." + name);
        const BindingFlags shared = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        enabled = api.GetProperty("IsSessionEnabled", shared)?.GetGetMethod(true)?.CreateDelegate(typeof(Func<bool>)) as Func<bool>;
        canFly = Find("FlightInputContext")?.GetProperty("CanFly", shared)?.GetGetMethod(true)?.CreateDelegate(typeof(Func<bool>)) as Func<bool>;
        orders = Find("TakeoffOrders");
        route = orders?.GetField("HasRoute", Member);
        heading = orders?.GetField("Heading", Member);
        waypoint = orders?.GetField("Waypoint", Member);
        if (route != null && heading != null && waypoint != null)
            pending = orders.GetMethod("Pending", shared, null, new[] { typeof(Aircraft) }, null)
                ?.CreateDelegate(typeof(Func<Aircraft, bool>)) as Func<Aircraft, bool>;

        altitude = new Adjustment(Find("AircraftAltitude"), "AircraftClimb", "AircraftDescend", "altitudeDisabled_", "targetAltitude_");
        speed = new Adjustment(Find("AircraftSpeed"), "AircraftSpeedUp", "AircraftSlowDown", "speedDisabled_", "RequestedSpeed");
    }

    internal static bool Rolling(Aircraft plane) =>
        plane.state == Aircraft.State.TakingOff && pending?.Invoke(plane) == true;

    internal static bool Queued(Aircraft plane, Waypoint point, float? requested)
    {
        var order = orders == null ? null : plane.GetComponent(orders);
        if (order == null || route.GetValue(order) is not true || !ReferenceEquals(waypoint.GetValue(order), point))
            return false;
        return point != null || requested.HasValue &&
            Mathf.Abs(Mathf.DeltaAngle((float)heading.GetValue(order), requested.Value)) < .01f;
    }

    internal static bool Available => enabled?.Invoke() == true && altitude?.Ready == true && speed?.Ready == true;

    // Wheel input goes directly to the two flight controls. The aircraft's
    // response to a drag is a separate rule (for example in incident modes).
    internal static bool AllowsStep(Aircraft plane, bool height) =>
        Available && plane.isActiveAndEnabled && (height ? altitude : speed).Control(plane) != null;

    internal static int Adjust(Aircraft plane, VoiceCommandKind kind)
    {
        if (!Available || canFly?.Invoke() != true) return 0;
        var action = kind is VoiceCommandKind.Climb or VoiceCommandKind.Descend ? altitude : speed;
        return action.Step(plane, kind is VoiceCommandKind.Climb or VoiceCommandKind.SpeedUp);
    }

    // Neither limits nor TCAS precedence are reproduced here. Even at a limit
    // the wheel action has its normal effects and the HUD reports its readback.
    sealed class Adjustment
    {
        readonly Type type;
        readonly MethodInfo increase, decrease;
        readonly FieldInfo disabled, level;
        readonly PropertyInfo request;
        internal bool Ready => increase != null && decrease != null && disabled != null && (level != null || request != null);

        internal Adjustment(Type type, string up, string down, string blocked, string target)
        {
            this.type = type;
            increase = type?.GetMethod(up, Member, null, Type.EmptyTypes, null);
            decrease = type?.GetMethod(down, Member, null, Type.EmptyTypes, null);
            disabled = type?.GetField(blocked, Member);
            level = type?.GetField(target, Member);
            request = type?.GetProperty(target, Member);
        }

        internal Component Control(Aircraft plane)
        {
            var component = plane.GetComponent(type);
            return component == null || disabled.GetValue(component) is true ? null : component;
        }

        internal int Step(Aircraft plane, bool up)
        {
            var component = Control(plane);
            if (component == null) return 0;
            (up ? increase : decrease).Invoke(component, null);
            return Convert.ToInt32(level?.GetValue(component) ?? request.GetValue(component));
        }
    }
}
