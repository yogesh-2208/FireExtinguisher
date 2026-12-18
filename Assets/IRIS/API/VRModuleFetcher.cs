using UnityEngine;
using UnityEngine.Networking;
using System;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// VRModuleFetcher — Fetches module structure from the API.
/// Use this to test the GET endpoint and to load action points dynamically.
/// Attach to any GameObject.
/// </summary>
public class VRModuleFetcher : MonoBehaviour
{
    [Header("API Configuration")]
    public string baseURL = "https://drydocksworld.spatioxr.app";

    [Header("Module to Fetch")]
    [Tooltip("Module code to fetch (e.g. FSP, EA, HI)")]
    public string moduleCode = "FSP";

    [Header("Options")]
    [Tooltip("Fetch automatically on Start")]
    public bool fetchOnStart = false;

    // Fetched data (accessible from other scripts)
    [HideInInspector] public ModuleData moduleData;
    [HideInInspector] public bool isLoaded = false;

    // Event fired when module data is loaded
    public event Action<ModuleData> OnModuleLoaded;

    private void Start()
    {
        if (fetchOnStart)
            FetchModule();
    }

    /// <summary>
    /// Call this to fetch module structure from the API.
    /// </summary>
    public void FetchModule()
    {
        StartCoroutine(GetModule(moduleCode));
    }

    /// <summary>
    /// Fetch a specific module by code.
    /// </summary>
    public void FetchModule(string code)
    {
        moduleCode = code;
        StartCoroutine(GetModule(code));
    }

    private IEnumerator GetModule(string code)
    {
        isLoaded = false;
        string url = baseURL + "/api/vr/" + code;

        Debug.Log("[VRModule] Fetching: " + url);

        using (UnityWebRequest req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[VRModule] Error: " + req.error);
                Debug.LogError("[VRModule] Response: " + req.downloadHandler.text);
                yield break;
            }

            string responseText = req.downloadHandler.text;
            Debug.Log("[VRModule] Response: " + responseText);

            moduleData = JsonUtility.FromJson<ModuleData>(responseText);
            isLoaded = true;

            // Log summary
            int learningSections = moduleData.learning != null ? moduleData.learning.sections.Length : 0;
            int evalSections = moduleData.evaluation != null ? moduleData.evaluation.sections.Length : 0;

            int totalAPs = 0;
            if (moduleData.learning != null)
                foreach (var s in moduleData.learning.sections)
                    totalAPs += s.actionPoints != null ? s.actionPoints.Length : 0;
            if (moduleData.evaluation != null)
                foreach (var s in moduleData.evaluation.sections)
                    totalAPs += s.actionPoints != null ? s.actionPoints.Length : 0;

            Debug.Log("[VRModule] Loaded: " + moduleData.name + " (" + moduleData.code + ")");
            Debug.Log("[VRModule] Learning sections: " + learningSections + " | Evaluation sections: " + evalSections);
            Debug.Log("[VRModule] Total action points: " + totalAPs);

            // Fire event
            OnModuleLoaded?.Invoke(moduleData);
        }
    }

    /// <summary>
    /// Returns a flat list of all action point IDs + names from the loaded module.
    /// Useful for populating VRActionTracker.actionPoints.
    /// </summary>
    public List<VRActionTracker.ActionPointEntry> GetAllActionPoints()
    {
        var list = new List<VRActionTracker.ActionPointEntry>();
        if (moduleData == null) return list;

        void AddFromSections(SectionGroup group)
        {
            if (group == null || group.sections == null) return;
            foreach (var sec in group.sections)
            {
                if (sec.actionPoints == null) continue;
                foreach (var ap in sec.actionPoints)
                {
                    list.Add(new VRActionTracker.ActionPointEntry
                    {
                        actionId = ap.id,
                        actionName = ap.text
                    });
                }
            }
        }

        AddFromSections(moduleData.learning);
        AddFromSections(moduleData.evaluation);

        return list;
    }

    // ── JSON Data Classes ──────────────────────────────────

    [Serializable]
    public class ModuleData
    {
        public string id;
        public string code;
        public string name;
        public string description;
        public SectionGroup learning;
        public SectionGroup evaluation;
    }

    [Serializable]
    public class SectionGroup
    {
        public Section[] sections;
    }

    [Serializable]
    public class Section
    {
        public string id;
        public string name;
        public ActionPoint[] actionPoints;
    }

    [Serializable]
    public class ActionPoint
    {
        public string id;
        public string text;
    }
}
