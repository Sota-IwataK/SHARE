using System;
using System.Globalization;
using UnityEngine;

/// <summary>Displays the room-global TaskPhase without changing Shared state or role UI.</summary>
[DisallowMultipleComponent]
public sealed class MinimalCoordinationPhaseCue : MonoBehaviour
{
    [SerializeField] private SharedTeamControlStateNetwork stateSource;
    [SerializeField] private TextMesh phaseText;
    [SerializeField] private TextMesh taskTimeText;
    [SerializeField] private float distanceFromHead = 0.85f;
    [SerializeField] private float heightAboveHead = 0.22f;

    private Transform view;
    private string displayedText;
    private string displayedTaskTime;

    public static string FormatTaskTime(double elapsedSeconds)
    {
        if (double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds) || elapsedSeconds < 0d)
        {
            elapsedSeconds = 0d;
        }

        long totalSeconds = (long)Math.Floor(elapsedSeconds);
        return string.Format(CultureInfo.InvariantCulture, "Task Time {0:00}:{1:00}",
            totalSeconds / 60, totalSeconds % 60);
    }

    public static string DisplayFor(TaskPhase phase)
    {
        switch (phase)
        {
            case TaskPhase.Independent: return "Independent";
            case TaskPhase.Preparing: return "Preparing";
            case TaskPhase.Ready: return "Ready";
            case TaskPhase.Transfer: return "Transfer";
            case TaskPhase.Released: return "Released";
            default: return "Unavailable";
        }
    }

    public void SetReferences(SharedTeamControlStateNetwork source, TextMesh text)
    {
        stateSource = source;
        phaseText = text;
    }

    private void Awake()
    {
        if (taskTimeText == null)
        {
            Transform child = transform.Find("TaskTimeText");
            GameObject textObject = child != null ? child.gameObject : new GameObject("TaskTimeText");
            textObject.transform.SetParent(transform, false);
            textObject.transform.localPosition = new Vector3(0f, -0.075f, 0f);
            taskTimeText = textObject.GetComponent<TextMesh>();
            if (taskTimeText == null) taskTimeText = textObject.AddComponent<TextMesh>();
            taskTimeText.anchor = TextAnchor.MiddleCenter;
            taskTimeText.alignment = TextAlignment.Center;
            taskTimeText.characterSize = 0.009f;
            taskTimeText.fontSize = 42;
            taskTimeText.color = Color.white;
        }
    }

    private void OnEnable()
    {
        displayedText = null;
        displayedTaskTime = null;
        Show("Unavailable", -1);
        UpdateTaskTime();
    }

    private void Update()
    {
        UpdateTaskTime();
        if (stateSource != null
            && stateSource == SharedTeamControlStateNetwork.Instance
            && SharedTeamState.TryReadControl(out SharedControlState state))
        {
            Show(DisplayFor(state.task_phase), state.sequence);
        }
        else
        {
            Show("Unavailable", -1);
        }
    }

    private void LateUpdate()
    {
        if (view == null || !view.gameObject.activeInHierarchy)
        {
            Camera activeCamera = Camera.main;
            view = activeCamera != null ? activeCamera.transform : null;
        }
        if (view == null) return;

        transform.SetPositionAndRotation(
            view.position + view.forward * distanceFromHead + view.up * heightAboveHead,
            view.rotation);
    }

    private void Show(string text, int sequence)
    {
        if (phaseText == null || displayedText == text) return;
        phaseText.text = text;
        displayedText = text;
        Debug.Log("[P1-MR-CUE] display=" + text + " sequence=" + sequence);
    }

    private void UpdateTaskTime()
    {
        if (taskTimeText == null) return;
        string text = FormatTaskTime(Time.realtimeSinceStartupAsDouble);
        if (text == displayedTaskTime) return;
        taskTimeText.text = text;
        displayedTaskTime = text;
    }
}
