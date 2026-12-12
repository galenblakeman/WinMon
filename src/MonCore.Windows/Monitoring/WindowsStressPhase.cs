namespace MonCore.Windows.Monitoring;

/// <summary>Versioned GPU workloads. Automatic runs each phase for an equal measurement interval.</summary>
public enum WindowsStressPhase
{
    Shader,
    Geometry,
    Texture,
    Automatic
}
