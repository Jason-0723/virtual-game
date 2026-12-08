using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 表情：模型沒有臉部骨架（blendshape），臉不能動，所以用三種方式一起表現情緒
// 1. 頭上的漫畫符號：！？♪⋯、汗滴、青筋（青筋和汗滴是用方塊畫的，不靠字型）
// 2. 頭部小動作：看手機低頭、被抓到猛抬頭、點頭、搖頭、歪頭
// 3. Mixamo 情緒動作（Animation/Mood/ 有放檔案才會用）：嚇一跳、抓頭、開心
public partial class CampaignDirector
{
    public enum Mood { None, Surprise, Question, Happy, Silent, Sweat, Angry, Caught }

    class HeadMove { public string kind; public float start, dur; }
    readonly Dictionary<Animator, HeadMove> heads = new Dictionary<Animator, HeadMove>();
    readonly Dictionary<Animator, GameObject> symbols = new Dictionary<Animator, GameObject>();
    public Mood LastMood { get; private set; }   // 給自動測試檢查

    // 從台詞猜心情：主管的動作（Angry／Nod／Shake）優先，其次看標點和關鍵字
    public static Mood Guess(string text, string anim = null)
    {
        if (anim == "Angry") return Mood.Angry;
        if (anim == "Shake") return Mood.Sweat;
        if (text.Contains("！！") || text.Contains("搞什麼") || text.Contains("怎麼又")) return Mood.Angry;
        if (text.Contains("哈") || text.Contains("謝") || text.Contains("太好") || text.Contains("恭喜") || text.Contains("加油") || text.Contains("歡迎")) return Mood.Happy;
        if (text.Contains("？")) return Mood.Question;
        if (text.Contains("！")) return Mood.Surprise;
        if (text.Contains("⋯") || text.Contains("…")) return Mood.Silent;
        return anim == "Nod" ? Mood.Happy : Mood.None;
    }

    // 某個角色露出表情：符號 + 頭部動作（+ 站著的時候放 Mixamo 動作）
    public void Emote(Animator a, Mood m)
    {
        if (!a || m == Mood.None) return;
        LastMood = m;
        switch (m)
        {
            case Mood.Surprise: Symbol(a, "！", Gold); Head(a, "snap", 0.8f); Body(a, "Surprised"); break;
            case Mood.Caught: Symbol(a, "！", new Color(1, 0.35f, 0.3f)); Head(a, "snap", 1.2f); StartCoroutine(Later(1.2f, () => { Symbol(a, null, default, sweat: true); Head(a, "shake", 1f); })); break;
            case Mood.Question: Symbol(a, "？", new Color(0.5f, 0.8f, 1f)); Head(a, "tilt", 1.4f); Body(a, "Scratch"); break;
            case Mood.Happy: Symbol(a, "♪", new Color(1f, 0.6f, 0.75f)); Head(a, "nod", 0.9f); Body(a, "Happy"); break;
            case Mood.Silent: Symbol(a, "⋯", Color.white); Head(a, "down", 1.2f); break;
            case Mood.Sweat: Symbol(a, null, default, sweat: true); Head(a, "shake", 1f); Body(a, "Scratch"); break;
            case Mood.Angry: Symbol(a, null, default, anger: true); Head(a, "shake", 0.8f); break;
        }
    }

    static IEnumerator Later(float s, System.Action f) { yield return new WaitForSeconds(s); f(); }

    void Head(Animator a, string kind, float dur) => heads[a] = new HeadMove { kind = kind, start = Time.time, dur = dur };

    // Mixamo 情緒動作：只在站著（走動時、主管）放；坐著的人放站姿動作會整個人站起來
    void Body(Animator a, string state)
    {
        bool standing = a == boss || (a == player && walking);
        if (!standing || !a.HasState(0, Animator.StringToHash(state))) return;
        a.CrossFadeInFixedTime(state, 0.2f);
        StartCoroutine(Later(2.2f, () => { if (a) a.CrossFadeInFixedTime("Idle", 0.3f); }));
    }

    // 頭上的符號：一個小小的 World Space Canvas，跟著頭、面向鏡頭，2 秒後消失
    void Symbol(Animator a, string text, Color c, bool sweat = false, bool anger = false)
    {
        if (symbols.TryGetValue(a, out GameObject old) && old) Destroy(old);
        var g = new GameObject("Emote");
        var canvas = g.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 50;
        RectTransform rt = (RectTransform)g.transform;
        rt.sizeDelta = new Vector2(100, 100);
        rt.localScale = Vector3.one * 0.005f;
        if (text != null)
        {
            Text t = Ui.Label(rt, text, 80, c, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(120, 120), DayManager.UiFont, TextAnchor.MiddleCenter);
            t.fontStyle = FontStyle.Bold;
            t.gameObject.AddComponent<Outline>().effectDistance = new Vector2(3, -3);
        }
        if (sweat)   // 汗滴：一顆斜放的藍色方塊 + 白色亮點，掛在頭的右上
        {
            RectTransform d = Ui.Rect("Drop", rt, new Color(0.45f, 0.75f, 1f), new Vector2(0.5f, 0.5f), new Vector2(38, 10), new Vector2(26, 26));
            d.localRotation = Quaternion.Euler(0, 0, 45);
            Ui.Rect("Shine", d, Color.white, new Vector2(0.5f, 0.5f), new Vector2(-4, 4), new Vector2(6, 6));
        }
        if (anger)   // 青筋：四個紅色的「冂」角，排成十字形
        {
            for (int i = 0; i < 4; i++)
            {
                var corner = new GameObject("Vein", typeof(RectTransform)).GetComponent<RectTransform>();
                corner.SetParent(rt, false);
                corner.localRotation = Quaternion.Euler(0, 0, 90 * i);
                Ui.Rect("A", corner, new Color(0.9f, 0.1f, 0.1f), new Vector2(0.5f, 0.5f), new Vector2(14, 26), new Vector2(10, 30));
                Ui.Rect("B", corner, new Color(0.9f, 0.1f, 0.1f), new Vector2(0.5f, 0.5f), new Vector2(26, 14), new Vector2(30, 10));
            }
        }
        foreach (Graphic gr in g.GetComponentsInChildren<Graphic>()) gr.raycastTarget = false;
        symbols[a] = g;
        Destroy(g, 3.5f);   // 大約一句台詞的時間
    }

    // 在 LateUpdate 裡、動畫算完之後再把頭轉一下（所以會疊在原本的動作上）
    void FaceUpdate()
    {
        foreach (var kv in symbols)
        {
            if (!kv.Value || !kv.Key) continue;
            Transform h = kv.Key.GetBoneTransform(HumanBodyBones.Head);
            kv.Value.transform.position = h.position + Vector3.up * 0.3f + kv.Key.transform.right * 0.15f;
            if (!Camera.main) continue;
            kv.Value.transform.forward = Camera.main.transform.forward;
            // 鏡頭近（看手機的肩後鏡頭）就縮小，遠（走路鏡頭）就放大：畫面上看起來差不多大
            float dist = Vector3.Distance(Camera.main.transform.position, kv.Value.transform.position);
            kv.Value.transform.localScale = Vector3.one * 0.005f * Mathf.Clamp(dist / 4f, 0.3f, 1.5f);
        }
        if (player && phone) HeadTurn(player, "phone", 0);   // 滑手機：一直低著頭
        var done = new List<Animator>();
        foreach (var kv in heads)
        {
            float t = (Time.time - kv.Value.start) / kv.Value.dur;
            if (t >= 1 || !kv.Key) { done.Add(kv.Key); continue; }
            HeadTurn(kv.Key, kv.Value.kind, t);
        }
        foreach (Animator a in done) heads.Remove(a);
    }

    void HeadTurn(Animator a, string kind, float t)
    {
        Transform h = a.GetBoneTransform(HumanBodyBones.Head);
        if (!h) return;
        Vector3 right = a.transform.right, up = a.transform.up, fwd = a.transform.forward;
        float fade = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t));   // 開始和結束都是 0，不會突然跳
        Quaternion q = kind switch
        {
            "phone" => Quaternion.AngleAxis(22, right),
            "down" => Quaternion.AngleAxis(18 * fade, right),
            "snap" => Quaternion.AngleAxis(-14 * Mathf.Exp(-4 * t) * (t < 0.08f ? t / 0.08f : 1), right),
            "nod" => Quaternion.AngleAxis(12 * Mathf.Sin(t * Mathf.PI * 4) * fade, right),
            "shake" => Quaternion.AngleAxis(16 * Mathf.Sin(t * Mathf.PI * 6) * fade, up),
            "tilt" => Quaternion.AngleAxis(14 * fade, fwd),
            _ => Quaternion.identity,
        };
        h.rotation = q * h.rotation;
    }
}
