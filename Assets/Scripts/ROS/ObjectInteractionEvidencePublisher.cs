using System;
using System.Collections.Generic;
using MixedReality.Toolkit.SpatialManipulation;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;

/// <summary>
/// Local Quest writer for MRTK ObjectManipulator selection evidence. The component is
/// disabled on the avatar prefab until the experiment explicitly enables it.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkUserAvatar))]
public sealed class ObjectInteractionEvidencePublisher : MonoBehaviour
{
    [SerializeField] private string configuredWriterId = string.Empty;
    [SerializeField] private float activeHeartbeatIntervalSeconds = 1f;
    [SerializeField] private bool logStateChanges = true;

    private sealed class ActiveRelation
    {
        public NetworkedSharedSceneObject Target;
        public CanonicalBottleIdentity Identity;
        public readonly ObjectInteractionSelectionState Selection =
            new ObjectInteractionSelectionState();
    }

    private readonly Dictionary<int, ActiveRelation> activeRelations =
        new Dictionary<int, ActiveRelation>();
    private readonly List<int> retirementIds = new List<int>();
    private NetworkUserAvatar avatar;
    private ObjectInteractionWriterSession session;
    private ObjectInteractionEvidenceDispatcher dispatcher;
    private IObjectInteractionEvidenceSink offlineSink;
    private SharedMRParticipantId boundParticipant;
    private string boundWriterId;
    private XROrigin boundOrigin;
    private Transform boundHead;
    private readonly ObjectInteractionHeartbeatSchedule heartbeatSchedule =
        new ObjectInteractionHeartbeatSchedule();
    private static ObjectInteractionEvidencePublisher activePublisher;

    public string WriterSession => session != null ? session.WriterSession : string.Empty;
    public ulong NextSequence => session != null ? session.NextSequence : 0UL;
    public int ActiveRelationCount => activeRelations.Count;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        activePublisher = null;
    }

    private void Reset()
    {
        enabled = false;
    }

    private void Awake()
    {
        avatar = GetComponent<NetworkUserAvatar>();
    }

    private void Update()
    {
        if (!CanRemainWriter())
        {
            RetireSession("LocalAuthorityUnavailable");
            return;
        }
        if (dispatcher == null && !TryStartSession())
            return;
        if (!EnsureBoundWriter())
            return;
        TickHeartbeat(Time.realtimeSinceStartupAsDouble);
    }

    private void OnDisable()
    {
        RetireSession("ProducerDisabled");
    }

    private void OnDestroy()
    {
        RetireSession("ProducerDestroyed");
    }

    /// <summary>Test seam; installing a sink does not enable this component.</summary>
    public void SetOfflineSink(IObjectInteractionEvidenceSink sink)
    {
        if (dispatcher != null)
            throw new InvalidOperationException("Sink cannot change within a writer session");
        offlineSink = sink;
    }

    private bool CanRemainWriter()
    {
        if (avatar == null)
            avatar = GetComponent<NetworkUserAvatar>();
        return avatar != null && NetworkUserAvatar.Local == avatar
            && ObjectInteractionEvidenceContract.CanPublish(avatar.IsLocalUser,
                avatar.IsNetworkStateReady, avatar.ParticipantId, avatar.DeviceType,
                avatar.CurrentRole, avatar.RobotTarget);
    }

    private bool IsBoundWriterValid()
    {
        return dispatcher != null && CanRemainWriter()
            && avatar.ParticipantId == boundParticipant
            && string.Equals(configuredWriterId, boundWriterId, StringComparison.Ordinal)
            && boundHead != null && NetworkUserAvatar.LocalViewTransform == boundHead
            && boundHead.GetComponentInParent<XROrigin>() == boundOrigin;
    }

    private bool EnsureBoundWriter()
    {
        return EnsureBoundWriterBinding(CanRemainWriter(),
            avatar != null ? avatar.ParticipantId : SharedMRParticipantId.Unassigned,
            IsBoundWriterValid());
    }

    // Used by Update and every source callback, so a callback before the next Update
    // cannot send an old participant's retirement with the new participant's authority.
    private bool EnsureBoundWriterBinding(bool writerEligible,
        SharedMRParticipantId currentParticipant, bool bindingValid)
    {
        if (dispatcher == null)
            return false;
        if (writerEligible && currentParticipant == boundParticipant && bindingValid)
            return true;
        ClearWriterSession("WriterBindingChanged",
            writerEligible && currentParticipant == boundParticipant);
        return false;
    }

    private bool TryStartSession()
    {
        if (activePublisher != null && activePublisher != this)
            return false;
        if (!ObjectInteractionEvidenceContract.IsSafeWriterId(configuredWriterId))
            return false;
        Transform head = NetworkUserAvatar.LocalViewTransform;
        Camera mainCamera = Camera.main; // Bound once; never searched during steady state.
        if (mainCamera == null || head != mainCamera.transform)
            return false;
        XROrigin origin = head != null ? head.GetComponentInParent<XROrigin>() : null;
        if (origin == null || origin.Origin == null || head == null
            || !head.IsChildOf(origin.Origin.transform))
            return false;
        try
        {
            var newSession = new ObjectInteractionWriterSession(avatar.ParticipantId,
                configuredWriterId, new ObjectInteractionStopwatchClock());
            dispatcher = new ObjectInteractionEvidenceDispatcher(avatar.ParticipantId,
                newSession, offlineSink ?? new RosTcpObjectInteractionEvidenceSink());
            session = newSession;
        }
        catch (ArgumentException exception)
        {
            Debug.LogError("[ObjectInteraction] Invalid writer configuration: "
                + exception.Message, this);
            return false;
        }
        boundParticipant = avatar.ParticipantId;
        boundWriterId = configuredWriterId;
        boundHead = head;
        boundOrigin = origin;
        activePublisher = this;
        NetworkedSharedSceneObject.ObjectManipulatorSelectEntered += OnSelectionEntered;
        NetworkedSharedSceneObject.ObjectManipulatorSelectExited += OnSelectionExited;
        NetworkedSharedSceneObject.ObjectManipulatorSourceInvalidated += OnSourceInvalidated;
        heartbeatSchedule.Reset(Time.realtimeSinceStartupAsDouble,
            activeHeartbeatIntervalSeconds);
        Debug.Log("[ObjectInteraction] writer_started participant=" + boundParticipant
            + " writer=" + boundWriterId + " session=" + session.WriterSession, this);
        return true;
    }

    private void OnSelectionEntered(NetworkedSharedSceneObject target,
        IXRSelectInteractor interactor)
    {
        if (!EnsureBoundWriter()
            || !IsLocalInteractor(interactor) || target == null)
            return;
        if (!ParticipantTargetIdentityResolver.TryResolve(
            target, out CanonicalBottleIdentity identity, out _))
        {
            RetireTarget(target, "BindingUnavailable");
            return;
        }
        int targetId = UnityObjectIdentity.LocalId(target);
        if (activeRelations.TryGetValue(targetId, out ActiveRelation active))
        {
            if (active.Identity != identity)
            {
                RetireTarget(target, "BindingChanged");
            }
            else
            {
                active.Selection.Enter(interactor); // Duplicate callback is not a new event.
                return;
            }
        }
        var relation = new ActiveRelation { Target = target, Identity = identity };
        relation.Selection.Enter(interactor);
        activeRelations[targetId] = relation;
        Emit(identity, ObjectInteractionTruth.True, "SelectEnter");
    }

    private void OnSelectionExited(NetworkedSharedSceneObject target,
        IXRSelectInteractor interactor)
    {
        if (dispatcher == null || target == null
            || !activeRelations.TryGetValue(UnityObjectIdentity.LocalId(target), out ActiveRelation active))
            return;
        if (!EnsureBoundWriter())
            return;
        if (!IsLocalInteractor(interactor))
        {
            RetireTarget(target, "InteractorOrAuthorityUnknown");
            return;
        }
        if (!ParticipantTargetIdentityResolver.TryResolve(
            target, out CanonicalBottleIdentity current, out _)
            || current != active.Identity)
        {
            RetireTarget(target, "ExitPairingUnknown");
            return;
        }
        ObjectInteractionTruth? exit = active.Selection.Exit(interactor);
        if (exit == ObjectInteractionTruth.Unknown)
        {
            RetireTarget(target, "ExitPairingUnknown");
            return;
        }
        if (!exit.HasValue)
            return;
        activeRelations.Remove(UnityObjectIdentity.LocalId(target));
        Emit(active.Identity, ObjectInteractionTruth.False, "SelectExit");
    }

    private void OnSourceInvalidated(NetworkedSharedSceneObject target)
    {
        if (target != null && EnsureBoundWriter())
            RetireTarget(target, "SourceInvalidated");
    }

    private bool IsLocalInteractor(IXRSelectInteractor interactor)
    {
        return interactor != null && ObjectInteractionEvidenceContract.IsLocalInteractorTransform(
            interactor.transform, boundHead, boundOrigin);
    }

    private void HeartbeatActiveRelations()
    {
        retirementIds.Clear();
        foreach (KeyValuePair<int, ActiveRelation> pair in activeRelations)
        {
            ActiveRelation active = pair.Value;
            if (!IsRelationStillVerified(active))
            {
                retirementIds.Add(pair.Key);
                continue;
            }
            Emit(active.Identity, ObjectInteractionTruth.True, "Heartbeat");
        }
        for (int i = 0; i < retirementIds.Count; i++)
        {
            int id = retirementIds[i];
            if (activeRelations.TryGetValue(id, out ActiveRelation active))
            {
                activeRelations.Remove(id);
                Emit(active.Identity, ObjectInteractionTruth.Unknown, "HeartbeatValidationFailed");
            }
        }
        retirementIds.Clear();
    }

    private void TickHeartbeat(double now)
    {
        if (heartbeatSchedule.TryConsumeDue(now, activeHeartbeatIntervalSeconds,
            activeRelations.Count > 0))
            HeartbeatActiveRelations();
    }

    private bool IsRelationStillVerified(ActiveRelation active)
    {
        if (active.Target == null || !active.Target.isActiveAndEnabled
            || !ParticipantTargetIdentityResolver.TryResolve(
                active.Target, out CanonicalBottleIdentity current, out _)
            || current != active.Identity)
            return false;
        ObjectManipulator manipulator = active.Target.GetComponent<ObjectManipulator>();
        if (manipulator == null || !manipulator.isActiveAndEnabled)
            return false;
        foreach (object selector in active.Selection.Selectors)
        {
            IXRSelectInteractor interactor = selector as IXRSelectInteractor;
            if (!IsLocalInteractor(interactor)
                || !manipulator.interactorsSelecting.Contains(interactor))
                return false;
        }
        return active.Selection.Count > 0;
    }

    private void RetireTarget(NetworkedSharedSceneObject target, string reason)
    {
        int id = UnityObjectIdentity.LocalId(target);
        if (!activeRelations.TryGetValue(id, out ActiveRelation active))
            return;
        activeRelations.Remove(id);
        Emit(active.Identity, ObjectInteractionTruth.Unknown, reason);
    }

    private void RetireSession(string reason)
    {
        ClearWriterSession(reason, CanRemainWriter()
            && avatar.ParticipantId == boundParticipant);
    }

    private void ClearWriterSession(string reason, bool canEmitRetirement)
    {
        if (dispatcher == null)
            return;
        NetworkedSharedSceneObject.ObjectManipulatorSelectEntered -= OnSelectionEntered;
        NetworkedSharedSceneObject.ObjectManipulatorSelectExited -= OnSelectionExited;
        NetworkedSharedSceneObject.ObjectManipulatorSourceInvalidated -= OnSourceInvalidated;
        // The last verified full key is used only to retire an already active relation.
        if (canEmitRetirement)
        {
            foreach (ActiveRelation active in activeRelations.Values)
                Emit(active.Identity, ObjectInteractionTruth.Unknown, reason);
        }
        activeRelations.Clear();
        retirementIds.Clear();
        dispatcher = null;
        session = null;
        boundHead = null;
        boundOrigin = null;
        boundWriterId = null;
        heartbeatSchedule.Reset(0d, float.NaN);
        if (activePublisher == this)
            activePublisher = null;
    }

    private bool ValidHeartbeatInterval()
    {
        return ObjectInteractionHeartbeatSchedule.IsValidInterval(activeHeartbeatIntervalSeconds);
    }

    private void Emit(CanonicalBottleIdentity identity, ObjectInteractionTruth state,
        string cause)
    {
        if (dispatcher == null)
            return;
        bool emitted = dispatcher.TryEmit(identity, state,
            out ObjectInteractionEvidenceData attempted, out string reason);
        if (logStateChanges && (cause != "Heartbeat" || !emitted))
        {
            Debug.Log("[ObjectInteraction] cause=" + cause
                + " participant=" + boundParticipant
                + " writer=" + boundWriterId
                + " writerSession=" + (session != null ? session.WriterSession : "<none>")
                + " sequence=" + attempted.Sequence
                + " clockDomain=" + attempted.ClockDomain
                + " timestampNs=" + attempted.SourceTimestampNs
                + " key=" + identity + " state=" + state
                + " emitted=" + emitted + " reason=" + reason, this);
        }
    }
}
