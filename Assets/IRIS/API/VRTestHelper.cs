using UnityEngine;

/// <summary>
/// VRTestHelper — Drop this on a GameObject to test APIs from the Inspector.
/// Uses context menu (right-click component) to trigger test functions.
/// </summary>
public class VRTestHelper : MonoBehaviour
{
    [Header("References")]
    public VRModuleFetcher moduleFetcher;
    public VRActionTracker actionTracker;

    [Header("Test Config")]
    public string testModuleCode = "FSP";
    public int testActionIndex = 0;

    /// <summary>
    /// Test: Fetch module structure. Check Console for output.
    /// </summary>
    [ContextMenu("Test — Fetch Module")]
    public void TestFetchModule()
    {
        if (moduleFetcher == null)
        {
            Debug.LogError("[Test] Assign VRModuleFetcher reference!");
            return;
        }
        moduleFetcher.FetchModule(testModuleCode);
    }

    /// <summary>
    /// Test: Start tracking an action point by index.
    /// </summary>
    [ContextMenu("Test — Start Action")]
    public void TestStartAction()
    {
        if (actionTracker == null)
        {
            Debug.LogError("[Test] Assign VRActionTracker reference!");
            return;
        }
        actionTracker.StartActionByIndex(testActionIndex);
        Debug.Log("[Test] Action started. Use 'Test — Complete Action' or 'Test — Fail Action' to end it.");
    }

    /// <summary>
    /// Test: Complete the currently active action.
    /// </summary>
    [ContextMenu("Test — Complete Action")]
    public void TestCompleteAction()
    {
        if (actionTracker == null)
        {
            Debug.LogError("[Test] Assign VRActionTracker reference!");
            return;
        }
        actionTracker.CompleteActionByIndex(testActionIndex);
    }

    /// <summary>
    /// Test: Fail the currently active action.
    /// </summary>
    [ContextMenu("Test — Fail Action")]
    public void TestFailAction()
    {
        if (actionTracker == null)
        {
            Debug.LogError("[Test] Assign VRActionTracker reference!");
            return;
        }
        actionTracker.FailActionByIndex(testActionIndex);
    }

    /// <summary>
    /// Test: Print current session info from PlayerPrefs.
    /// </summary>
    [ContextMenu("Test — Print Session Info")]
    public void TestPrintSession()
    {
        Debug.Log("═══════════════════════════════════════");
        Debug.Log("User ID:    " + PlayerPrefs.GetString(VRLoginManager.PREF_USER_ID, "(empty)"));
        Debug.Log("Session ID: " + PlayerPrefs.GetString(VRLoginManager.PREF_SESSION_ID, "(empty)"));
        Debug.Log("Device ID:  " + PlayerPrefs.GetString(VRLoginManager.PREF_DEVICE_ID, "(empty)"));
        Debug.Log("User Name:  " + PlayerPrefs.GetString(VRLoginManager.PREF_USER_NAME, "(empty)"));
        Debug.Log("═══════════════════════════════════════");
    }

    /// <summary>
    /// Test: Clear all session data (simulate logout).
    /// </summary>
    [ContextMenu("Test — Logout (Clear PlayerPrefs)")]
    public void TestLogout()
    {
        VRLoginManager.Logout();
        Debug.Log("[Test] Session cleared.");
    }
}
