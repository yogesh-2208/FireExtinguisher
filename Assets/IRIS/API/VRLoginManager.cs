using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine.Events;
using TMPro;
using System;
using System.Text;
using System.Collections;

/// <summary>
/// VRLoginManager — Attach to a GameObject in your Login scene.
/// Handles device authentication and user login.
/// Stores userId, sessionId, deviceId in PlayerPrefs for cross-scene access.
/// 
/// After successful login, fires OnLoginSuccess (UnityEvent) instead of 
/// loading a scene directly. Hook up any function in the Inspector:
/// load a scene, enable a panel, start a coroutine, etc.
/// </summary>
public class VRLoginManager : MonoBehaviour
{
    [Header("API Configuration")]
    public string baseURL = "https://drydocksworld.spatioxr.app";

    [Header("Device Configuration")]
    [Tooltip("Static serial number for the VR headset")]
    public string deviceSerial = "MQ3-0871";

    [Header("UI References")]
    [Tooltip("Input field where the trainee types their ID (e.g. TR-001)")]
    public TMP_InputField userIdInput;

    [Tooltip("Button that triggers login")]
    public Button loginButton;

    [Tooltip("Text element to show status/error messages")]
    public TMP_Text statusText;

    [Header("Events")]
    [Tooltip("Fired after successful login. Use this to load a scene, show a panel, etc.")]
    public UnityEvent OnLoginSuccess;

    [Tooltip("Fired when login fails. Error message is logged to console.")]
    public UnityEvent OnLoginFailed;

    [Tooltip("Fired when device authentication fails.")]
    public UnityEvent OnDeviceAuthFailed;

    // PlayerPrefs keys — use these from any script to read saved data
    public const string PREF_USER_ID = "vr_user_id";
    public const string PREF_SESSION_ID = "vr_session_id";
    public const string PREF_DEVICE_ID = "vr_device_id";
    public const string PREF_USER_NAME = "vr_user_name";
    public const string PREF_MODULES_JSON = "vr_assigned_modules";

    private void Start()
    {
        if (loginButton != null)
            loginButton.onClick.AddListener(OnLoginClicked);

        SetStatus("Enter your Trainee ID to begin.");

        // Auto-authenticate device on start
        StartCoroutine(AuthenticateDevice());
    }

    private void SetStatus(string msg)
    {
        if (statusText != null)
            statusText.text = msg;

        Debug.Log("[VRLogin] " + msg);
    }

    /// <summary>
    /// Called automatically on Start. Authenticates the device serial
    /// and stores the deviceId in PlayerPrefs.
    /// </summary>
    private IEnumerator AuthenticateDevice()
    {
        SetStatus("Authenticating device...");

        string json = "{\"serialNumber\": \"" + deviceSerial + "\"}";
        byte[] bodyRaw = Encoding.UTF8.GetBytes(json);

        using (UnityWebRequest req = new UnityWebRequest(baseURL + "/api/vr/device", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(bodyRaw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");

            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                SetStatus("Device auth failed: " + req.error);
                if (loginButton != null) loginButton.interactable = false;
                OnDeviceAuthFailed?.Invoke();
                yield break;
            }

            DeviceResponse response = JsonUtility.FromJson<DeviceResponse>(req.downloadHandler.text);

            if (response.success)
            {
                PlayerPrefs.SetString(PREF_DEVICE_ID, response.deviceId);
                PlayerPrefs.Save();
                SetStatus("Device verified. Enter your Trainee ID.");
                if (loginButton != null) loginButton.interactable = true;
            }
            else
            {
                SetStatus("Device rejected: " + response.error);
                if (loginButton != null) loginButton.interactable = false;
                OnDeviceAuthFailed?.Invoke();
            }
        }
    }

    /// <summary>
    /// Called when the login button is pressed.
    /// Can also be called from code: loginManager.OnLoginClicked();
    /// </summary>
    public void OnLoginClicked()
    {
        if (userIdInput == null || string.IsNullOrEmpty(userIdInput.text))
        {
            SetStatus("Please enter your Trainee ID.");
            return;
        }

        StartCoroutine(Login(userIdInput.text.Trim()));
    }

    /// <summary>
    /// Login with a specific user ID (call from code without needing the input field).
    /// </summary>
    public void LoginWithId(string userId)
    {
        StartCoroutine(Login(userId));
    }

    /// <summary>
    /// Sends login request. On success, stores session data in PlayerPrefs
    /// and invokes OnLoginSuccess event.
    /// </summary>
    private IEnumerator Login(string userId)
    {
        SetStatus("Logging in...");
        if (loginButton != null) loginButton.interactable = false;

        string deviceId = PlayerPrefs.GetString(PREF_DEVICE_ID, "");
        if (string.IsNullOrEmpty(deviceId))
        {
            SetStatus("Device not authenticated. Retrying...");
            yield return StartCoroutine(AuthenticateDevice());
            deviceId = PlayerPrefs.GetString(PREF_DEVICE_ID, "");
            if (string.IsNullOrEmpty(deviceId))
            {
                SetStatus("Device authentication failed.");
                OnLoginFailed?.Invoke();
                yield break;
            }
        }

        string json = "{\"userId\": \"" + userId + "\", \"deviceId\": \"" + deviceId + "\"}";
        byte[] bodyRaw = Encoding.UTF8.GetBytes(json);

        using (UnityWebRequest req = new UnityWebRequest(baseURL + "/api/vr/login", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(bodyRaw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");

            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                SetStatus("Login failed: " + req.error);
                if (loginButton != null) loginButton.interactable = true;
                OnLoginFailed?.Invoke();
                yield break;
            }

            string responseText = req.downloadHandler.text;
            Debug.Log("[VRLogin] Response: " + responseText);

            LoginResponse response = JsonUtility.FromJson<LoginResponse>(responseText);

            if (response.success)
            {
                // Save to PlayerPrefs for cross-scene access
                PlayerPrefs.SetString(PREF_USER_ID, userId);
                PlayerPrefs.SetString(PREF_SESSION_ID, response.sessionId);
                PlayerPrefs.SetString(PREF_USER_NAME, response.user.name);
                PlayerPrefs.SetString(PREF_MODULES_JSON, JsonUtility.ToJson(response.user));
                PlayerPrefs.Save();

                SetStatus("Welcome, " + response.user.name + "!");

                Debug.Log("[VRLogin] Session: " + response.sessionId);
                Debug.Log("[VRLogin] Modules: " + response.user.assignedModules.Length);

                // Fire success event — hook up in Inspector
                OnLoginSuccess?.Invoke();
            }
            else
            {
                SetStatus("Login failed: " + response.error);
                if (loginButton != null) loginButton.interactable = true;
                OnLoginFailed?.Invoke();
            }
        }
    }

    /// <summary>
    /// Call from anywhere to check if a user is logged in.
    /// </summary>
    public static bool IsLoggedIn()
    {
        return !string.IsNullOrEmpty(PlayerPrefs.GetString(PREF_SESSION_ID, ""));
    }

    /// <summary>
    /// Returns the logged-in user's display name, or empty string.
    /// </summary>
    public static string GetUserName()
    {
        return PlayerPrefs.GetString(PREF_USER_NAME, "");
    }

    /// <summary>
    /// Returns the current session ID, or empty string.
    /// </summary>
    public static string GetSessionId()
    {
        return PlayerPrefs.GetString(PREF_SESSION_ID, "");
    }

    /// <summary>
    /// Call to clear all saved session data (logout).
    /// </summary>
    public static void Logout()
    {
        PlayerPrefs.DeleteKey(PREF_USER_ID);
        PlayerPrefs.DeleteKey(PREF_SESSION_ID);
        //PlayerPrefs.DeleteKey(PREF_DEVICE_ID);
        PlayerPrefs.DeleteKey(PREF_USER_NAME);
        PlayerPrefs.DeleteKey(PREF_MODULES_JSON);
        PlayerPrefs.Save();
        Debug.Log("[VRLogin] Logged out, PlayerPrefs cleared.");
    }

    // ── JSON Response Classes ─────────────────────────────

    [Serializable]
    private class DeviceResponse
    {
        public bool success;
        public string deviceId;
        public string name;
        public string serial;
        public string status;
        public string location;
        public string error;
    }

    [Serializable]
    private class LoginResponse
    {
        public bool success;
        public string sessionId;
        public UserData user;
        public string error;
    }

    [Serializable]
    public class UserData
    {
        public string id;
        public string name;
        public ModuleInfo[] assignedModules;
    }

    [Serializable]
    public class ModuleInfo
    {
        public string id;
        public string code;
        public string name;
    }
}
