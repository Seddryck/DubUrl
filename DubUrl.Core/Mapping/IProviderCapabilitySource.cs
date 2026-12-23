namespace DubUrl.Mapping;

/// <summary>Exposes capabilities of a selected provider registration.</summary>
public interface IProviderCapabilitySource
{
    /// <summary>Gets the capability registered for the exact requested contract type.</summary>
    bool TryGetCapability<TCapability>(out TCapability? capability) where TCapability : class;
}
