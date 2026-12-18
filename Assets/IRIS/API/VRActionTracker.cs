using UnityEngine;
using UnityEngine.Networking;
using System;
using System.Text;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// VRActionTracker — Attach to a GameObject in your training scene.
/// Manages action point tracking: start, complete, fail.
/// Supports MULTIPLE concurrent actions — each action has its own timer.
/// Reads userId and sessionId from PlayerPrefs (set by VRLoginManager).
/// Duration is calculated in seconds between StartAction and CompleteAction/FailAction.
/// </summary>
public class VRActionTracker : MonoBehaviour
{
    [Header("API Configuration")]
    public string baseURL = "https://drydocksworld.spatioxr.app";

    [Header("Module Configuration")]
    [Tooltip("Module code — must match the code in the dashboard (e.g. FSP, EA)")]
    public string moduleCode = "FSP";

    [Header("Action Points")]
    [Tooltip("List of action points for this scene. Get IDs from the dashboard module page.")]
    public List<ActionPointEntry> actionPoints = new List<ActionPointEntry>();

    // Track multiple active actions simultaneously
    private Dictionary<string, ActiveAction> activeActions = new Dictionary<string, ActiveAction>();

    // Cached PlayerPrefs values
    private string userId;
    private string sessionId;
    private HashSet<string> completedActions = new HashSet<string>();
    private HashSet<string> failedActions = new HashSet<string>();
    [Serializable]
    public class ActionPointEntry
    {
        [Tooltip("UUID from the dashboard — action_points.id")]
        public string actionId;

        [Tooltip("Friendly name for logging (e.g. 'Identify Class A Fire')")]
        public string actionName;
    }

    private class ActiveAction
    {
        public string actionId;
        public string actionName;
        public float startTime;

        public ActiveAction(string id, string name, float time)
        {
            actionId = id;
            actionName = name;
            startTime = time;
        }
    }



    private void Start()
    {
        userId = PlayerPrefs.GetString(VRLoginManager.PREF_USER_ID, "");
        sessionId = PlayerPrefs.GetString(VRLoginManager.PREF_SESSION_ID, "");

        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(sessionId))
        {
            Debug.LogError("[VRAction] No session found! Make sure VRLoginManager ran first.");
        }
        else
        {
            Debug.Log("[VRAction] Ready — User: " + userId + " | Session: " + sessionId + " | Module: " + moduleCode);
        }
    }

    // ══════════════════════════════════════════════════════
    //  START ACTIONS
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Start tracking an action point by its UUID.
    /// Multiple actions can run at the same time.
    /// </summary>
    public void StartAction(string actionId)
    {
        if (activeActions.ContainsKey(actionId))
        {
            Debug.LogWarning("[VRAction] Action '" + actionId + "' is already running. Call CompleteAction or FailAction first.");
            return;
        }

        var entry = actionPoints.Find(a => a.actionId == actionId);
        string name = entry != null ? entry.actionName : actionId;

        activeActions[actionId] = new ActiveAction(actionId, name, Time.time);

        Debug.Log("[VRAction] STARTED: " + name + " (" + actionId + ") | Active: " + activeActions.Count);
    }

    /// <summary>
    /// Start tracking by index (0-based) from the actionPoints list.
    /// </summary>
    public void StartActionByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count)
        {
            Debug.LogError("[VRAction] Invalid index: " + index);
            return;
        }
        StartAction(actionPoints[index].actionId);
    }

    // ══════════════════════════════════════════════════════
    //  COMPLETE ACTIONS
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Mark a specific action as COMPLETED by its UUID.
    /// Calculates duration from when StartAction was called.
    /// </summary>
    public void CompleteAction(string actionId)
    {
        EndAction(actionId, "completed");
    }

    /// <summary>
    /// Mark a specific action as COMPLETED by its index in the actionPoints list.
    /// </summary>
    public void CompleteActionByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count)
        {
            Debug.LogError("[VRAction] Invalid index: " + index);
            return;
        }
        CompleteAction(actionPoints[index].actionId);
    }

    // ══════════════════════════════════════════════════════
    //  FAIL ACTIONS
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Mark a specific action as FAILED by its UUID.
    /// </summary>
    public void FailAction(string actionId)
    {
        EndAction(actionId, "failed");
    }

    /// <summary>
    /// Mark a specific action as FAILED by its index in the actionPoints list.
    /// </summary>
    public void FailActionByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count)
        {
            Debug.LogError("[VRAction] Invalid index: " + index);
            return;
        }
        FailAction(actionPoints[index].actionId);
    }


    /// <summary>
    /// Fail ALL remaining actions (including not started ones)
    /// Used when evaluation fails.
    /// </summary>
    public void FailAllRemainingActions()
    {
        Debug.Log("[VRAction] FAILING ONLY REMAINING ACTIONS");

        // Copy active list first (important)
        var activeIds = new List<string>(activeActions.Keys);

        // 1. Fail all ACTIVE actions properly
        foreach (var id in activeIds)
        {
            EndAction(id, "failed"); // already sends API
        }

        // 2. Fail ONLY not started actions (no duplicates)
        foreach (var action in actionPoints)
        {
            // Skip if already handled
            if (completedActions.Contains(action.actionId)) continue;
            if (failedActions.Contains(action.actionId)) continue;

            // Skip active (already failed above)
            if (activeIds.Contains(action.actionId)) continue;

            Debug.Log("[VRAction] AUTO FAIL: " + action.actionName);

            failedActions.Add(action.actionId);

            // Only ONE API call here
            StartCoroutine(SendAction(action.actionId, 0f, "failed"));
        }
    }

    // ══════════════════════════════════════════════════════
    //  DIRECT RECORD (skip start/end, provide your own duration)
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Record an action directly with a known duration. Does not need StartAction.
    /// </summary>
    public void RecordAction(string actionId, float durationSeconds, string status)
    {
        var entry = actionPoints.Find(a => a.actionId == actionId);
        string name = entry != null ? entry.actionName : actionId;

        Debug.Log("[VRAction] RECORD: " + name + " | " + status + " | " + durationSeconds.ToString("F1") + "s");

        StartCoroutine(SendAction(actionId, durationSeconds, status));
    }

    /// <summary>
    /// Record by index with a known duration.
    /// </summary>
    public void RecordActionByIndex(int index, float durationSeconds, string status)
    {
        if (index < 0 || index >= actionPoints.Count)
        {
            Debug.LogError("[VRAction] Invalid index: " + index);
            return;
        }
        RecordAction(actionPoints[index].actionId, durationSeconds, status);
    }

    // ══════════════════════════════════════════════════════
    //  CANCEL
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Cancel a specific action without sending to API.
    /// </summary>
    public void CancelAction(string actionId)
    {
        if (activeActions.ContainsKey(actionId))
        {
            Debug.Log("[VRAction] CANCELLED: " + activeActions[actionId].actionName);
            activeActions.Remove(actionId);
        }
    }

    /// <summary>
    /// Cancel by index.
    /// </summary>
    public void CancelActionByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count) return;
        CancelAction(actionPoints[index].actionId);
    }

    /// <summary>
    /// Cancel ALL active actions without sending to API.
    /// </summary>
    public void CancelAllActions()
    {
        Debug.Log("[VRAction] CANCELLED ALL — " + activeActions.Count + " actions cleared.");
        activeActions.Clear();
    }

    // ══════════════════════════════════════════════════════
    //  STATUS QUERIES
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Returns true if the specified action is currently being tracked.
    /// </summary>
    public bool IsActionActive(string actionId)
    {
        return activeActions.ContainsKey(actionId);
    }

    /// <summary>
    /// Returns true if the action at the given index is active.
    /// </summary>
    public bool IsActionActiveByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count) return false;
        return activeActions.ContainsKey(actionPoints[index].actionId);
    }

    /// <summary>
    /// Returns true if ANY action is currently being tracked.
    /// </summary>
    public bool HasActiveActions()
    {
        return activeActions.Count > 0;
    }

    /// <summary>
    /// Returns how many actions are currently being tracked.
    /// </summary>
    public int GetActiveActionCount()
    {
        return activeActions.Count;
    }

    /// <summary>
    /// Returns elapsed seconds for a specific action, or 0 if not active.
    /// </summary>
    public float GetElapsed(string actionId)
    {
        if (activeActions.ContainsKey(actionId))
            return Time.time - activeActions[actionId].startTime;
        return 0f;
    }

    /// <summary>
    /// Returns elapsed seconds by index.
    /// </summary>
    public float GetElapsedByIndex(int index)
    {
        if (index < 0 || index >= actionPoints.Count) return 0f;
        return GetElapsed(actionPoints[index].actionId);
    }

    /// <summary>
    /// Returns the name of an active action, or null if not active.
    /// </summary>
    public string GetActiveActionName(string actionId)
    {
        if (activeActions.ContainsKey(actionId))
            return activeActions[actionId].actionName;
        return null;
    }

    /// <summary>
    /// Returns a list of all currently active action IDs.
    /// </summary>
    public List<string> GetAllActiveActionIds()
    {
        return new List<string>(activeActions.Keys);
    }

    // ══════════════════════════════════════════════════════
    //  BULK OPERATIONS
    // ══════════════════════════════════════════════════════

    /// <summary>
    /// Complete ALL active actions at once. Each gets its own duration.
    /// </summary>
    public void CompleteAllActions()
    {
        var ids = new List<string>(activeActions.Keys);
        foreach (var id in ids)
        {
            EndAction(id, "completed");
        }
    }

    /// <summary>
    /// Fail ALL active actions at once.
    /// </summary>
    public void FailAllActions()
    {
        var ids = new List<string>(activeActions.Keys);
        foreach (var id in ids)
        {
            EndAction(id, "failed");
        }
    }

    // ══════════════════════════════════════════════════════
    //  INTERNAL
    // ══════════════════════════════════════════════════════

    private void EndAction(string actionId, string status)
    {
        if (!activeActions.ContainsKey(actionId))
        {
            Debug.LogWarning("[VRAction] Action '" + actionId + "' is not active. Call StartAction first.");
            return;
        }

        ActiveAction action = activeActions[actionId];
        float durationSeconds = Time.time - action.startTime;

        activeActions.Remove(actionId);

        if (status == "completed")
            completedActions.Add(actionId);
        else if (status == "failed")
            failedActions.Add(actionId);

        Debug.Log("[VRAction] " + status.ToUpper() + ": " + action.actionName + " | Duration: " + durationSeconds.ToString("F1") + "s | Still active: " + activeActions.Count);

        StartCoroutine(SendAction(actionId, durationSeconds, status));
    }

    private IEnumerator SendAction(string actionId, float durationSeconds, string status)
    {
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(sessionId))
        {
            Debug.LogError("[VRAction] Cannot send — no session. userId or sessionId is empty.");
            yield break;
        }

        string json = "{" +
            "\"userId\": \"" + userId + "\"," +
            "\"sessionId\": \"" + sessionId + "\"," +
            "\"actionId\": \"" + actionId + "\"," +
            "\"duration\": " + durationSeconds.ToString("F1") + "," +
            "\"status\": \"" + status + "\"" +
        "}";

        string url = baseURL + "/api/vr/" + moduleCode + "/action";
        byte[] bodyRaw = Encoding.UTF8.GetBytes(json);

        using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(bodyRaw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");

            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[VRAction] API Error: " + req.error);
                Debug.LogError("[VRAction] Response: " + req.downloadHandler.text);
                yield break;
            }

            string responseText = req.downloadHandler.text;
            Debug.Log("[VRAction] Recorded: " + responseText);

            ActionResponse response = JsonUtility.FromJson<ActionResponse>(responseText);
            if (response.success)
            {
                Debug.Log("[VRAction] Attempt #" + response.recorded.attempt + " saved.");
            }
            else
            {
                Debug.LogError("[VRAction] Server error: " + response.error);
            }
        }
    }

    // ── JSON Response Classes ──────────────────────────────

    [Serializable]
    private class ActionResponse
    {
        public bool success;
        public string module;
        public RecordedData recorded;
        public string error;
    }

    [Serializable]
    private class RecordedData
    {
        public string actionId;
        public int attempt;
        public string status;
        public float duration;
    }
}
