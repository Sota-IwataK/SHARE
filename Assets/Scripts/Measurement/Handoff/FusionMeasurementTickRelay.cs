#if FUSION_WEAVER && FUSION2
using Fusion;
namespace ShareMr.Measurement
{
    // Added only after explicit ON and validated bindings. Lifecycle stays on a normal MonoBehaviour:
    // Fusion SimulationBehaviour Unity messages require registration and cannot bootstrap themselves.
    public sealed class FusionMeasurementTickRelay:SimulationBehaviour,IAfterTick
    {
        public FusionBottleMeasurementAdapter owner;
        void IAfterTick.AfterTick(){if(owner!=null&&owner.isActiveAndEnabled)owner.AfterSourceTick();}
    }
}
#endif
