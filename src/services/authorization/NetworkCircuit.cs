using System.Diagnostics.Metrics;

namespace OrbitPay.Authorization;

/// <summary>Estado do circuito da rede de cartões: 0 fechado, 1 aberto, 2 meio-aberto.</summary>
public static class NetworkCircuit
{
    private static int _state;
    private static readonly Meter Meter = new(AuthorizationHandler.TelemetryName);

    static NetworkCircuit() =>
        Meter.CreateObservableGauge("orbit.circuit.state", () => Volatile.Read(ref _state),
            description: "Circuito da rede de cartões: 0 fechado, 1 aberto, 2 meio-aberto");

    public static void Set(int state) => Volatile.Write(ref _state, state);

    /// <summary>Publica o gauge desde a subida, com o circuito fechado.</summary>
    public static void Initialize() => Set(0);
}
