using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// 闖關版的導演：三天 × 5 關，內容在 Resources/levels.json
// 每一關：有人來找你（臉部特寫＋選擇）→ 你在座位的電腦上玩小遊戲（鏡頭在肩膀後面）→ 結果卡
// 每天下班：起身走到主管旁邊談話（兩人中景／臉部特寫，主管會點頭、搖頭、生氣）
// 選項每次都打亂順序；偷懶、說謊會累積「技術債」，讓後面的關卡變難
public partial class CampaignDirector : MonoBehaviour   // 詐騙支線在 CampaignDirector.Scam.cs
{
    // 一句台詞：who 是 boss／lewis／suzie／martha／you；ifFlag／notFlag 讓前面的選擇改變後面的對話；trust 是這句話讓主管信任加減多少
    [Serializable] public class Say { public string who, text, anim, ifFlag, notFlag; public int trust; }
    // ifFlag／notFlag：這個選項只在某些情況出現；life：下班後的生活（回不回家、赴不赴約）
    [Serializable] public class Choice { public string text, reply, anim, flag, ifFlag, notFlag; public int trust, debt, life; public Say[] more; }
    // 下班後手機跳出的訊息：from 是誰傳的，lines 是對方的訊息，choices 是你怎麼回
    [Serializable] public class Phone { public string from, time; public string[] lines; public Choice[] choices; }
    [Serializable] public class Level { public string id, name, game, speaker, line, learn; public float seconds; public int diff; public Choice[] choices; public Say[] pre; }
    [Serializable] public class Talk { public string line, anim, ifFlag; public Choice[] choices; public Say[] pre; }
    // gloom：陰雨（0～1）；pings：玩小遊戲時跳出來的訊息；night：下班後留在公司的獨白（加班、趕工）
    [Serializable] public class Day { public string name, intro; public bool interview; public float gloom; public Level[] levels; public Talk[] endTalk; public Say[] morning, night; public string[] pings; public Phone phone; }
    [Serializable] public class Data { public Day[] days; }
    [Serializable] class Progress { public int day, level, trust, debt, life; public float playTime; public string[] starIds, flags; public int[] starVals; }

    [Header("角色")]
    public Animator player, boss;
    public Animator lewis, suzie, martha;
    public Transform seat, bossDeskSpot, talkSpotPlayer, talkSpotBoss, interviewSpot;
    [Header("鏡頭")]
    public CinemachineCamera gameCam, deskCam, deskFace, bossDeskFace, twoShot, playerFace, bossFace, lewisFace, suzieFace, marthaFace, interviewCam, phoneCam, walkCam;
    [Header("螢幕")]
    public RectTransform monitorArea;
    public Text monitorStatus;

    public enum Phase { Card, Map, Talk, Game, Result, Ending }
    public Phase Now { get; private set; }
    public bool WaitingContinue { get; private set; }
    public bool WaitingChoice { get; private set; }
    public MonitorGame CurrentGame { get; private set; }
    public int Trust => trust;
    public int Debt => debt;
    public bool HasFlag(string f) => flags.Contains(f);
    public int TotalStars { get { int s = 0; foreach (int v in stars.Values) s += v; return s; } }
    public List<string> LastChoices { get; } = new List<string>();   // 給測試：上一次選項畫面的順序
    public string Ending { get; private set; }
    public Transform Focus => dofTarget;   // 給測試：現在特寫的是誰的頭
    public float SubtitleTop => bar.activeSelf ? (BarY + BarH) / 900f : 0;   // 給測試：字幕列頂端在畫面多高（0～1）
    public int MaxStars { get { int n = 0; foreach (Day d in data.days) if (!(d.interview && flags.Contains(SkipInterview))) n += d.levels.Length * 3; return n; } }
    const string SkipInterview = "skip_interview";   // 跳過面試直接上班：結局的星星門檻不算面試那 30 顆

    Data data;
    float playTime;   // 總遊戲時長：開場到結局
    AudioSource sfx;
    AudioClip buzz, tick, tickHigh, click;
    GameObject pausePanel;
    int saveDay = -1, saveLevel;   // 最近一次存檔的位置；-1 = 還沒存
    const string SaveKey = "campaign_progress";
    readonly Dictionary<string, int> stars = new Dictionary<string, int>();
    readonly HashSet<string> flags = new HashSet<string>();
    readonly Dictionary<string, MonitorGame> games = new Dictionary<string, MonitorGame>();
    int trust = 50, debt, life;
    int picked = -1;
    readonly System.Random rng = new System.Random();
    GameObject ui, bar, fade;
    Text whoText, lineText, hud, clock, cheer;
    float cheerUntil;
    RectTransform choiceBox;
    Text hint;
    bool lineWaiting;   // 字幕列在等你按「繼續」
    DepthOfField dof;
    Transform dofTarget;
    CinemachineCamera activeCam;
    bool interviewing;   // 面試中：主管是面試官，站在白板前
    OfficeLife office;   // 時間、天氣、訊息、主管走過、桌上的東西
    int curDay;

    void Awake()
    {
        data = JsonUtility.FromJson<Data>(Resources.Load<TextAsset>("levels").text);
        GameObject monitor = monitorArea.GetComponentInParent<Canvas>().gameObject;
        monitor.GetComponent<Canvas>().worldCamera = Camera.main;   // 滑鼠點世界空間的 UI 要知道是哪台相機
        void Add<T>(string key, Action<T> set = null) where T : MonitorGame
        {
            T g = monitor.AddComponent<T>();
            g.area = monitorArea; g.status = monitorStatus; g.mistake = Cheer; g.countdown = s => sfx.PlayOneShot(s <= 3 ? tickHigh : tick);
            set?.Invoke(g);
            games[key] = g;
        }
        Add<BugGame>("bug");
        Add<DiffGame>("diff");
        Add<LoadGame>("load");
        Add<DeployGame>("deploy");
        Add<SortGame>("triage", g => g.phishing = false);
        Add<SortGame>("phish", g => g.phishing = true);
        Add<BackupGame>("backup");
        Add<PasswordGame>("password");
        Add<PlanGame>("plan");
        Add<BisectGame>("bisect");
        Add<FirewallGame>("firewall");
        Add<ChecklistGame>("checklist");
        Add<JargonGame>("jargon");
        Add<RestartGame>("restart");
        Add<RouteGame>("route");
        // 面試：資工系基礎
        Add<RobotGame>("robot");
        Add<VariableGame>("variable");
        Add<BinaryGame>("binary");
        Add<ArrayGame>("array");
        Add<LoopGame>("loop");
        Add<QueueGame>("queue");
        Add<StackGame>("stack");
        Add<BubbleGame>("bubble");
        Add<TreeGame>("tree");
        Add<CipherGame>("cipher");
    }

    void Start()
    {
        Volume v = FindFirstObjectByType<Volume>();
        if (v) v.profile.TryGet(out dof);
        sfx = gameObject.AddComponent<AudioSource>();
        sfx.ignoreListenerPause = true;   // 暫停畫面的按鈕也要有聲音
        click = ProceduralAudio.Click(); buzz = ProceduralAudio.Buzz(); tick = ProceduralAudio.Tick(false); tickHigh = ProceduralAudio.Tick(true);
        BuildUi();
        office = gameObject.AddComponent<OfficeLife>();
        office.Init(this, seat, ui.transform);
        SitAtDesk();
        StartCoroutine(Run());
    }

    // ───── 三天的流程 ─────
    IEnumerator Run()
    {
        int startDay = 0, startLevel = 0;
        bool resume = false;
        if (Load() is Progress p)
        {
            Day sd = data.days[p.day];
            yield return Card("上次的進度還在", $"上次玩到：{sd.name}\n{sd.levels[p.level].id}　{sd.levels[p.level].name}\n\n要從這一關繼續，還是從頭開始？", "繼續上次進度", null, "從頭開始", () => resume = true);
            if (resume) { Restore(p); startDay = p.day; startLevel = p.level; }
            else PlayerPrefs.DeleteKey(SaveKey);
        }
        // 新遊戲：可以從面試開始，也可以跳過面試直接上班
        if (!resume && data.days.Length > 1 && data.days[0].interview)
        {
            yield return Card("工程師的一天", "要從哪裡開始？\n\n【從面試開始】銘傳大學校園徵才，10 關資工基本功，拿到一半以上的星星就錄取。\n\n【直接上班】跳過面試，你已經是「火箭外送」的新進工程師，直接上班三天。",
                "從面試開始", null, "直接上班", null, () => { startDay = 1; flags.Add(SkipInterview); });
        }
        for (int d = startDay; d < data.days.Length; d++)
        {
            Day day = data.days[d];
            curDay = d;
            if (d > 0) yield return Fade(1);   // 換日（早上的光、桌上的東西）在黑幕裡做，不會看到太陽倒轉
            office.BeginDay(d, day.gloom);
            office.RefreshDesk();
            if (d > 0)
            {
                SitAtDesk();
                yield return new WaitForSeconds(0.2f);
                yield return Fade(0);
            }
            interviewing = day.interview;
            if (interviewing) { boss.transform.SetPositionAndRotation(interviewSpot.position, interviewSpot.rotation); Cut(interviewCam, null); }
            yield return Card(day.name, day.intro, interviewing ? "開始面試" : "開始上班");
            if (!(resume && d == startDay))   // 接續存檔時，這天的開場已經聽過了（存檔裡的信任也已經算過）
            {
                Now = Phase.Talk;
                // 上班第一天：站起來自己走過去認識同事；之後每天早上的閒聊都在電腦上的工作群組裡
                if (d > 0 && data.days[d - 1].interview) yield return MeetCoworkers(day.morning);
                else yield return Lines(day.morning, atDesk: true);
                PhoneClose();
                bar.SetActive(false);
            }
            for (int i = d == startDay ? startLevel : 0; i < day.levels.Length; i++)
            {
                Level lv = day.levels[i];
                SaveAt(d, i);
                office.SetLevel(i, day.levels.Length);
                office.RefreshDesk();
                yield return Map(lv);
                yield return LevelTalk(lv);
                while (true)
                {
                    int got = -1;
                    string summary = "";
                    yield return Play(lv, (s, msg) => { got = s; summary = msg; });
                    stars[lv.id] = Mathf.Max(stars.TryGetValue(lv.id, out int old) ? old : 0, got);
                    bool retry = false;
                    yield return Result(lv, got, summary, r => retry = r);
                    if (!retry) break;
                }
            }
            if (interviewing)
            {
                bool hired = false;
                yield return InterviewEnd(day, h => hired = h);
                if (!hired) yield break;
                continue;
            }
            yield return DayEnd(d);
        }
        yield return ShowEnding();
    }

    // ───── 存檔：每關開頭存一次，下次可以從那一關接著玩 ─────
    void SaveAt(int d, int i)
    {
        saveDay = d; saveLevel = i;
        var p = new Progress { day = d, level = i, trust = trust, debt = debt, life = life, playTime = playTime, flags = new string[flags.Count], starIds = new string[stars.Count], starVals = new int[stars.Count] };
        flags.CopyTo(p.flags);
        stars.Keys.CopyTo(p.starIds, 0);
        stars.Values.CopyTo(p.starVals, 0);
        PlayerPrefs.SetString(SaveKey, JsonUtility.ToJson(p));
        PlayerPrefs.Save();
    }

    // 讀不到、或關卡內容改過對不上，就當作沒有存檔
    Progress Load()
    {
        if (!PlayerPrefs.HasKey(SaveKey)) return null;
        Progress p = JsonUtility.FromJson<Progress>(PlayerPrefs.GetString(SaveKey));
        bool ok = p != null && p.day >= 0 && p.day < data.days.Length && p.level >= 0 && p.level < data.days[p.day].levels.Length;
        return ok ? p : null;
    }

    void Restore(Progress p)
    {
        trust = p.trust; debt = p.debt; life = p.life; playTime = p.playTime;
        foreach (string f in p.flags) flags.Add(f);
        for (int k = 0; k < p.starIds.Length; k++) stars[p.starIds[k]] = p.starVals[k];
    }

    void ClearSave() { PlayerPrefs.DeleteKey(SaveKey); saveDay = -1; }

    // 關掉遊戲時把這一關之前累積的遊戲時間也存起來
    void OnApplicationQuit()
    {
        if (saveDay >= 0) SaveAt(saveDay, saveLevel);
    }

    // ───── 暫停：Esc 或右上角按鈕 ─────
    void TogglePause()
    {
        bool pause = !pausePanel;
        Time.timeScale = pause ? 0 : 1;
        AudioListener.pause = pause;
        if (!pause) { Destroy(pausePanel); pausePanel = null; return; }
        Vector2 mid = new Vector2(0.5f, 0.5f);
        pausePanel = Ui.Rect("Pause", ui.transform, new Color(0, 0, 0, 0.8f), mid, Vector2.zero, new Vector2(4000, 3000)).gameObject;
        Ui.Label(pausePanel.transform, "暫停中", 56, Gold, mid, new Vector2(0, 160), new Vector2(800, 80), DayManager.TitleFont, TextAnchor.MiddleCenter);
        Ui.Label(pausePanel.transform, "退出後，下次可以從這一關的開頭繼續玩", 26, Color.white, mid, new Vector2(0, 80), new Vector2(1000, 40), DayManager.UiFont, TextAnchor.MiddleCenter);
        Ui.Button(pausePanel.transform, "繼續遊戲", Gold, Ink, new Vector2(0, -20), new Vector2(360, 80), DayManager.UiFont, TogglePause);
        Ui.Button(pausePanel.transform, "退出遊戲", new Color(1, 1, 1, 0.85f), Ink, new Vector2(0, -120), new Vector2(360, 80), DayManager.UiFont, Quit);
    }

    void Quit()
    {
        if (saveDay >= 0) SaveAt(saveDay, saveLevel);
        Time.timeScale = 1;
        AudioListener.pause = false;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    void SitAtDesk()
    {
        player.transform.SetPositionAndRotation(seat.position, seat.rotation);
        player.CrossFadeInFixedTime("Typing", 0f);
        boss.gameObject.SetActive(true);   // 下班傳訊息時主管先走了，回到座位時再出現
        boss.transform.SetPositionAndRotation(bossDeskSpot.position, bossDeskSpot.rotation);
        boss.CrossFadeInFixedTime("Idle", 0f);
        Cut(deskCam, null);
    }

    // ───── 關卡地圖 ─────
    IEnumerator Map(Level next)
    {
        Now = Phase.Map;
        Cut(deskCam, null);
        GameObject map = Ui.Rect("Map", ui.transform, new Color(0.07f, 0.07f, 0.09f, 0.88f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1300, 760)).gameObject;
        string head = $"{office.ClockText}　　" + (interviewing ? $"面試關卡　　★ {TotalStars} / {data.days[0].levels.Length * 3}　　拿到一半以上的星星就錄取" : $"關卡地圖　　★ {TotalStars} / {MaxStars}　　主管信任 {trust}　　技術債 {debt}");
        Ui.Label(map.transform, head, 30, Gold, new Vector2(0.5f, 1), new Vector2(0, -30), new Vector2(1200, 50), DayManager.TitleFont, TextAnchor.UpperCenter);
        int row = 0;
        foreach (Day day in data.days)
        {
            if (day.interview != interviewing) continue;   // 面試時只看面試關卡，上班時只看上班的三天
            Ui.Label(map.transform, day.name, 26, Color.white, new Vector2(0, 1), new Vector2(40, -120 - row * 190), new Vector2(600, 40), DayManager.UiFont, TextAnchor.UpperLeft);
            int r = row;
            for (int i = 0; i < day.levels.Length; i++)
            {
                Level lv = day.levels[i];
                int c = i % 5;
                r = row + i / 5;
                bool done = stars.ContainsKey(lv.id), current = lv == next;
                Color bg = current ? Gold : done ? new Color(1, 1, 1, 0.18f) : new Color(1, 1, 1, 0.06f);
                RectTransform node = Ui.Rect("Node", map.transform, bg, new Vector2(0, 1), new Vector2(40 + c * 248, -165 - r * 190), new Vector2(236, 130));
                string st = done ? new string('★', stars[lv.id]) + new string('☆', 3 - stars[lv.id]) : current ? "▶ 下一關" : "（未解鎖）";
                string hard = "難度 " + new string('▮', lv.diff + 1) + new string('▯', 5 - lv.diff);   // 越後面越難
                Ui.Label(node, $"{lv.id}　{lv.name}\n{hard}\n{st}", 22, current ? Ink : Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(226, 124), DayManager.UiFont, TextAnchor.MiddleCenter);
                if (current) node.gameObject.AddComponent<Button>().onClick.AddListener(() => WaitingContinue = false);
            }
            row = r + 1;
        }
        Ui.Button(map.transform, $"開始 {next.id}　{next.name}", Gold, Ink, new Vector2(0, -330), new Vector2(520, 80), DayManager.UiFont, () => WaitingContinue = false);
        WaitingContinue = true;
        while (WaitingContinue) yield return null;
        Destroy(map);
    }

    // ───── 關卡前：有人來找你 ─────
    IEnumerator LevelTalk(Level lv)
    {
        Now = Phase.Talk;
        yield return Lines(lv.pre, atDesk: true);
        yield return Says(lv.speaker, lv.line, "Talk");
        Choice c = null;
        yield return Choose(lv.choices, x => c = x);
        yield return PlayerSays(c.text, atDesk: true);
        yield return Says(lv.speaker, c.reply, string.IsNullOrEmpty(c.anim) ? "Talk" : c.anim);
        Apply(c);
        yield return Lines(c.more, atDesk: true);
        PhoneClose();
        bar.SetActive(false);
    }

    // 一串台詞：條件不符的跳過；說話的是「you」就切到你的臉
    IEnumerator Lines(Say[] lines, bool atDesk)
    {
        if (lines == null) yield break;
        foreach (Say s in lines)
        {
            if (!Allowed(s.ifFlag, s.notFlag)) continue;
            if (s.who == "you") yield return PlayerSays(s.text, atDesk);
            else yield return Says(s.who, s.text, string.IsNullOrEmpty(s.anim) ? "Talk" : s.anim);
            trust = Mathf.Clamp(trust + s.trust, 0, 100);
        }
    }

    bool Allowed(string ifFlag, string notFlag) =>
        (string.IsNullOrEmpty(ifFlag) || flags.Contains(ifFlag)) && (string.IsNullOrEmpty(notFlag) || !flags.Contains(notFlag));

    void Apply(Choice c)
    {
        trust = Mathf.Clamp(trust + c.trust, 0, 100);
        debt = Mathf.Max(0, debt + c.debt);
        life += c.life;
        if (!string.IsNullOrEmpty(c.flag)) flags.Add(c.flag);
    }

    // ───── 螢幕小遊戲 ─────
    IEnumerator Play(Level lv, Action<int, string> done)
    {
        Cut(gameCam, null);
        if (interviewing) player.transform.SetPositionAndRotation(seat.position, seat.rotation);   // 從面試官前面坐回電腦前
        player.CrossFadeInFixedTime("Typing", 0.2f);
        MonitorGame g = games[lv.game];
        yield return HowToCard(lv, g);
        Now = Phase.Game;
        hud.gameObject.SetActive(true);
        hud.text = $"{lv.id}　{lv.name}";
        for (int n = 3; n > 0; n--) { monitorStatus.text = $"{lv.name}　{n}"; yield return new WaitForSeconds(0.6f); }
        CurrentGame = g;
        int difficulty = lv.diff + Mathf.Min(2, debt / 2);   // 技術債每 2 點，難度 +1（最多 +2）
        bool finished = false;
        g.Begin(difficulty, lv.seconds, (s, msg) => { finished = true; done(s, msg); });
        office.GameStart(g, lv.seconds, data.days[curDay].pings, interviewing);
        while (!finished) yield return null;
        office.GameEnd();
        CurrentGame = null;
        hud.gameObject.SetActive(false);
        yield return new WaitForSeconds(0.8f);
    }

    IEnumerator Result(Level lv, int got, string summary, Action<bool> retry)
    {
        Now = Phase.Result;
        string title = got > 0 ? $"過關！　{new string('★', got)}{new string('☆', 3 - got)}" : "沒過關⋯⋯";
        string body = $"{summary}\n\n【小知識】{lv.learn}";
        if (got > 0 || interviewing) { yield return Card(title, body, interviewing && got == 0 ? "下一題（面試只有一次機會）" : "回關卡地圖"); retry(false); }
        else
        {
            bool again = false;
            yield return Card(title, body, "再試一次", null, "跳過（0 星）", () => again = true, () => again = false);
            retry(again);
        }
    }

    // ───── 下班：主管先走了，傳訊息到你的電腦（不用走到辦公區、鏡頭也不用來回切） ─────
    IEnumerator DayEnd(int d)
    {
        Day day = data.days[d];
        int dayStars = 0;
        foreach (Level lv in day.levels) dayStars += stars.TryGetValue(lv.id, out int s) ? s : 0;
        yield return Fade(1);
        office.Evening();
        SitAtDesk();
        boss.gameObject.SetActive(false);
        yield return new WaitForSeconds(0.3f);
        yield return Fade(0);

        Now = Phase.Talk;
        const string Joe = "主管 Joe";
        PhoneOpen(Joe, "18:05");
        // 工作表現也會影響主管信任：只靠嘴巴說好話不夠
        string verdict;
        if (dayStars >= day.levels.Length * 2.5f) { trust = Mathf.Min(100, trust + 4); verdict = $"今天拿了 {dayStars} 顆星，做得很好。"; }
        else if (dayStars >= day.levels.Length * 1.5f) verdict = $"今天 {dayStars} 顆星。還可以，但還有進步的空間。";
        else { trust = Mathf.Max(0, trust - 6); verdict = $"今天只有 {dayStars} 顆星。我們得好好談談。"; }
        yield return PhoneSay(Joe, verdict);

        foreach (Talk t in day.endTalk)
        {
            if (!Allowed(t.ifFlag, null)) continue;
            yield return PhoneLines(Joe, t.pre);
            yield return PhoneSay(Joe, t.line);
            Choice c = null;
            yield return Choose(t.choices, x => c = x);
            yield return PhoneMine(c.text);
            yield return PhoneSay(Joe, c.reply);
            Apply(c);
            yield return PhoneLines(Joe, c.more);
        }
        yield return PhoneTalk(day.phone);
        PhoneClose();
        bar.SetActive(false);
        yield return Night(day);
        if (d < data.days.Length - 1)
            yield return Card($"{day.name}　結束", $"今天的星星 {dayStars} / {day.levels.Length * 3}\n主管信任 {trust}　技術債 {debt}\n\n技術債越高，明天的關卡就越難。", "回家睡一覺");
    }

    // ───── 接著家人或朋友傳訊息來：同一個聊天視窗，換一個聊天室 ─────
    IEnumerator PhoneTalk(Phone ph)
    {
        if (ph == null || string.IsNullOrEmpty(ph.from)) yield break;   // JsonUtility 沒寫的物件欄位不是 null，是空的
        Now = Phase.Talk;
        PhoneOpen(ph.from, ph.time);
        foreach (string line in ph.lines) yield return PhoneSay(ph.from, line);
        Choice c = null;
        yield return Choose(ph.choices, x => c = x);
        yield return PhoneMine(c.text);
        yield return PhoneSay(ph.from, c.reply);
        Apply(c);
    }

    // ───── 下班後留在公司：只剩你和桌上的檯燈（加班、偷偷趕工） ─────
    IEnumerator Night(Day day)
    {
        bool any = false;
        if (day.night != null) foreach (Say s in day.night) any |= Allowed(s.ifFlag, s.notFlag);
        if (!any) yield break;
        Animator[] others = { lewis, suzie, martha, boss };
        yield return Fade(1);
        SitAtDesk();
        foreach (Animator a in others) a.gameObject.SetActive(false);
        office.Night(true);
        office.RefreshDesk();
        yield return new WaitForSeconds(0.3f);
        yield return Fade(0);
        Now = Phase.Talk;
        yield return Lines(day.night, atDesk: true);
        PhoneClose();
        bar.SetActive(false);
        yield return Fade(1);
        office.Night(false);
        foreach (Animator a in others) a.gameObject.SetActive(true);
        yield return Fade(0);
    }

    // ───── 面試結束：星星過半才錄取 ─────
    IEnumerator InterviewEnd(Day day, Action<bool> hired)
    {
        int got = 0, max = day.levels.Length * 3;
        foreach (Level lv in day.levels) got += stars.TryGetValue(lv.id, out int s) ? s : 0;
        Now = Phase.Talk;
        Cut(interviewCam, null);
        bool pass = got * 2 > max;
        if (pass) yield return Says("boss", $"{got} 顆星，超過一半了。資工的基本功很扎實，下週一來上班吧！", "Nod");
        else yield return Says("boss", $"{got} 顆星⋯⋯還差一點點。基本功再練練，下次再來。", "Shake");
        bar.SetActive(false);
        interviewing = false;
        trust = 50; debt = 0;   // 面試時 Joe 還不是你的主管：錄取後信任從 50 重新算
        hired(pass);
        if (pass) { yield return Card("錄取！", $"面試拿到 ★ {got} / {max}，超過一半。\n\n你成為「火箭外送」的新進工程師。\n接下來，是真正上班的三天。", "去上班"); yield break; }
        EndWith("結局：面試沒過", $"面試拿到 ★ {got} / {max}，要超過一半才會錄取。\n\n沒關係，每個工程師都被拒絕過。把小知識再看一次，下次一定可以。");
    }

    void EndWith(string title, string body)
    {
        ClearSave();
        Now = Phase.Ending;
        Ending = title;
        StartCoroutine(Card(title, body + $"\n\n{PlayTime}\n\n你不是一個人，辛苦了。累了，請找人說說話：衛福部安心專線 1925", "再玩一次", () => SceneManager.LoadScene(SceneManager.GetActiveScene().name)));
    }

    // 結局的信任門檻（亂選平均落在 50 上下，認真選才拿得到 75 以上）
    public const int TrustPromote = 75, TrustHonest = 60, TrustSurvive = 45;
    const string FailTitle = "結局：試用期沒過";

    IEnumerator ShowEnding()
    {
        ClearSave();
        int s = TotalStars;
        string title, body;
        if (flags.Contains("scapegoat")) { title = "結局：通過試用期，但⋯⋯"; body = "你通過了試用期，報告上那個漏洞，掛的是你的名字。\n主管對你很好。你常常想起簽名那天，手有點抖。"; }
        else if (trust >= TrustPromote && s >= MaxStars * 0.72f) { title = "結局：轉正加薪"; body = "三天撐過來了，表現和信任都很漂亮。人資寄來轉正通知，還附了一點加薪。"; }
        // 拒絕背鍋也要有一定的信任：不然主管只會覺得你難搞
        else if ((flags.Contains("whistle") || flags.Contains("together")) && trust >= TrustHonest) { title = "結局：準時下班的人"; body = "你沒有替任何人背鍋，也沒有藏任何錯誤。\n週五 18:00，你準時走出大門，雨剛好停了。"; }
        else if (trust >= TrustSurvive) { title = "結局：撐過第一週"; body = "不算完美，但你撐過來了。下週一，還有新的關卡在等你。"; }
        else { title = FailTitle; body = "主管說：「你很努力，但我們需要更能溝通的人。」\n工程師不只寫程式，也要誠實、會求助、會說不。"; }
        // 生活：這一週有沒有好好回家、赴約、回訊息
        if (life >= 3) body += "\n週末你回家吃了媽媽煮的飯，也補送了阿凱生日禮物。工作很重要，但你沒有弄丟自己的生活。";
        else if (life <= -1) body += "\n這一週，你手機裡有好幾個沒回的對話框。記得：工作只是生活的一部分。";
        // 試用期沒過：回家路上手機跳出海外高薪職缺廣告，點進去就是詐騙園區支線
        if (title == FailTitle)
        {
            bool apply = false;
            yield return JobAd(x => apply = x);
            if (apply) { yield return ScamBranch(); yield break; }
            body += "\n回家路上，手機跳出「年薪 300 萬、免經驗」的海外職缺。你刪掉了它。這一步，你做得很好。";
        }
        Now = Phase.Ending;
        Ending = title;
        body = $"★ {s} / {MaxStars}　　主管信任 {trust}　　技術債 {debt}\n{PlayTime}\n\n{body}\n\n你不是一個人，辛苦了。累了，請找人說說話：衛福部安心專線 1925";
        StartCoroutine(Card(title, body, "再玩一次", () => SceneManager.LoadScene(SceneManager.GetActiveScene().name)));
    }

    // ───── 對話小工具 ─────
    Animator Who(string speaker) => speaker == "lewis" ? lewis : speaker == "suzie" ? suzie : speaker == "martha" ? martha : boss;
    string Name(string speaker) => speaker == "lewis" ? "學長 阿傑" : speaker == "suzie" ? "設計師 小美" : speaker == "martha" ? "PM 瑪莎" : scamMode ? "幹部" : interviewing ? "面試官 Joe" : "主管 Joe";

    IEnumerator Says(string speaker, string text, string anim)
    {
        Animator a = Who(speaker);
        Emote(a, Guess(text, anim));
        if (InGroupChat) { yield return GroupSay(Name(speaker), text); yield break; }
        if (walking || interviewing)   // 面對面聊（週一打招呼、面試）：從兩人側邊拍，兩個人都入鏡
        {
            if (interviewing) StandForInterview();
            TalkShot(a);
            if (interviewing) boss.CrossFadeInFixedTime(anim, 0.25f);
            yield return Line(Name(speaker), text);
            if (interviewing) boss.CrossFadeInFixedTime("Idle", 0.3f);
            yield break;
        }
        bool standingTalk = boss.transform.position == talkSpotBoss.position;
        CinemachineCamera cam = speaker == "lewis" ? lewisFace : speaker == "suzie" ? suzieFace : speaker == "martha" ? marthaFace : interviewing ? interviewCam : standingTalk ? bossFace : bossDeskFace;
        Cut(cam, a.GetBoneTransform(HumanBodyBones.Head));
        if (a == boss) boss.CrossFadeInFixedTime(anim, 0.25f);   // 同事坐著打字，不換動作
        yield return Line(Name(speaker), text);
        if (a == boss) boss.CrossFadeInFixedTime("Idle", 0.3f);
    }

    // 對話中你回話時，鏡頭留在對方身上（像站在旁邊聽他說），不會每一句都轉來轉去
    // 只有自言自語（旁邊沒有人在跟你講話）才拍你的臉
    bool InConversation => activeCam == bossDeskFace || activeCam == bossFace || activeCam == twoShot || activeCam == interviewCam
                           || activeCam == lewisFace || activeCam == suzieFace || activeCam == marthaFace;

    IEnumerator PlayerSays(string text, bool atDesk)
    {
        Emote(player, Guess(text));
        if (phone && !walking) { yield return PhoneMine(text); yield break; }   // 群組裡：你的回話就是送出一則訊息
        if (walking || interviewing) atDesk = false;
        if (interviewing) { StandForInterview(); TalkShot(boss); }   // 面試時你先開口也是側拍兩人
        else if (!InConversation && !walking) Cut(atDesk ? deskFace : playerFace, player.GetBoneTransform(HumanBodyBones.Head));
        if (!atDesk) player.CrossFadeInFixedTime("Talk", 0.25f);
        yield return Line("你", text);
        if (!atDesk) player.CrossFadeInFixedTime("Idle", 0.3f);
    }

    IEnumerator Line(string who, string text)
    {
        ShowBar(who, text);
        hint.gameObject.SetActive(true);
        lineWaiting = WaitingContinue = true;
        while (WaitingContinue) yield return null;
        lineWaiting = false;
        hint.gameObject.SetActive(false);
    }

    // 選項打亂順序再顯示：不會永遠「第一個就是對的」
    IEnumerator Choose(Choice[] choices, Action<Choice> result)
    {
        var order = new List<Choice>();
        foreach (Choice c in choices) if (Allowed(c.ifFlag, c.notFlag)) order.Add(c);   // 有些選項只在某些情況出現
        Shuffle(order, rng);
        LastChoices.Clear();
        foreach (Choice c in order) LastChoices.Add(c.text);
        if (!bar.activeSelf) ShowBar("你", "你怎麼回答？");   // 字幕列留著對方剛說的那一句，邊看邊選
        picked = -1;
        ShowChoices(LastChoices);
        WaitingChoice = true;
        while (picked < 0) yield return null;
        WaitingChoice = false;
        ClearChoices();
        result(order[picked]);
    }

    public static void Shuffle<T>(IList<T> list, System.Random r)
    {
        for (int i = list.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
    }

    // 給自動試玩用
    public void Continue() => WaitingContinue = false;
    public void Pick(int i) => picked = i;
    public int ChoiceCount => LastChoices.Count;

    // 切鏡頭：只開這一台；臉部特寫時打開景深並對焦到臉
    void Cut(CinemachineCamera cam, Transform focus)
    {
        foreach (var c in new[] { gameCam, deskCam, deskFace, bossDeskFace, twoShot, playerFace, bossFace, lewisFace, suzieFace, marthaFace, interviewCam, phoneCam, walkCam })
            if (c && c != cam) c.gameObject.SetActive(false);
        cam.gameObject.SetActive(true);
        activeCam = cam;
        dofTarget = focus;
        if (dof) dof.active = focus != null;
    }

    // 兩個人面對面講話的鏡頭（參考握手照片）：站在兩人側邊、稍微偏你的後方，對方的臉看得比較清楚
    void TalkShot(Animator other)
    {
        Vector3 pa = player.transform.position, pb = other.transform.position;
        Vector3 d = Flat(pb - pa).normalized, side = Vector3.Cross(Vector3.up, d);
        Vector3 eye = pa + Vector3.up * 1.5f;
        if (Physics.Raycast(eye, side, 1.6f)) side = -side;   // 這邊是牆或桌子就換另一邊
        twoShot.transform.position = eye + side * 1.3f - d * 0.5f;
        twoShot.transform.LookAt(Vector3.Lerp(pa, pb, 0.6f) + Vector3.up * 1.3f);
        twoShot.Lens.FieldOfView = 45;
        if (activeCam != twoShot) Cut(twoShot, other.GetBoneTransform(HumanBodyBones.Head));
    }

    // 面試時你站在面試官前面（小遊戲時再坐回電腦前）
    void StandForInterview()
    {
        Vector3 f = interviewSpot.forward;
        player.transform.SetPositionAndRotation(interviewSpot.position + f * 0.85f, Quaternion.LookRotation(-f));
        if (activeCam != twoShot) player.CrossFadeInFixedTime("Idle", 0f);
    }

    Billboard[] tags;

    void LateUpdate()
    {
        bool clicked = Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame && EventSystem.current && EventSystem.current.currentSelectedGameObject;
        if (clicked || (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame)) sfx.PlayOneShot(click);
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && Now != Phase.Ending) TogglePause();
        DialogueKeys();
        FaceUpdate();
        if (Now != Phase.Ending) playTime += Time.deltaTime;
        clock.text = $"遊戲時間 {(int)playTime / 60:00}:{(int)playTime % 60:00}";
        if (cheer.gameObject.activeSelf && Time.time > cheerUntil) cheer.gameObject.SetActive(false);
        // 浮空名牌只在對話時出現：看地圖、玩小遊戲時會擋住畫面
        tags ??= FindObjectsByType<Billboard>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (Billboard t in tags)
        {
            bool show = Now == Phase.Talk && !((interviewing || scamMode) && t.transform.IsChildOf(boss.transform))
                        && !(walking && Camera.main && Vector3.Distance(t.transform.position, Camera.main.transform.position) < 4.5f);   // 走路時離鏡頭太近的名牌會變超大、擋住畫面   // 面試時主管還不是你的主管，名牌先藏起來
            if (t.gameObject.activeSelf != show) t.gameObject.SetActive(show);
        }
        if (dof && dof.active && dofTarget) dof.focusDistance.value = Vector3.Distance(activeCam.transform.position, dofTarget.position);
    }

    // ───── UI（執行時才畫）─────
    static readonly Color Gold = new Color32(0xf2, 0xb3, 0x3d, 255), Ink = new Color32(0x15, 0x17, 0x1c, 255);

    const float BarY = 0, BarH = 200, ChoiceW = 600;

    void BuildUi()
    {
        ui = new GameObject("Campaign UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        ui.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        ui.GetComponent<Canvas>().sortingOrder = 10;
        var scaler = ui.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);   // 比 1920×1080 小 = 整個畫面 UI 放大 1.2 倍
        scaler.matchWidthOrHeight = 0.5f;
        Font f = DayManager.UiFont;

        hud = Ui.Label(ui.transform, "", 30, Gold, new Vector2(0.5f, 1), new Vector2(0, -24), new Vector2(1000, 50), f, TextAnchor.UpperCenter);
        hud.gameObject.SetActive(false);
        clock = Ui.Label(ui.transform, "", 24, Color.white, new Vector2(0, 1), new Vector2(24, -18), new Vector2(400, 36), f, TextAnchor.UpperLeft);
        cheer = Ui.Label(monitorArea.parent, "", 30, Color.white, new Vector2(0.5f, 0.5f), new Vector2(200, 235), new Vector2(500, 60), f, TextAnchor.MiddleRight);
        cheer.gameObject.SetActive(false);
        Button pauseBtn = Ui.Button(ui.transform, "暫停（Esc）", new Color(0.07f, 0.07f, 0.09f, 0.7f), Color.white, Vector2.zero, new Vector2(190, 50), f, TogglePause);
        var pr = (RectTransform)pauseBtn.transform;
        pr.anchorMin = pr.anchorMax = pr.pivot = new Vector2(1, 1);
        pr.anchoredPosition = new Vector2(-20, -14);
        pauseBtn.GetComponentInChildren<Text>().fontSize = 22;

        // 字幕列：整條貼著畫面最下面，名字和台詞置中；點一下或按空白鍵繼續
        RectTransform barRt = Ui.Rect("Subtitle", ui.transform, new Color(0.04f, 0.04f, 0.06f, 0.8f), new Vector2(0.5f, 0), new Vector2(0, BarY), new Vector2(0, BarH));
        barRt.anchorMin = new Vector2(0, 0); barRt.anchorMax = new Vector2(1, 0);   // 左右撐滿，寬螢幕也不會露出兩邊
        bar = barRt.gameObject;
        bar.AddComponent<Button>().onClick.AddListener(() => { if (lineWaiting) WaitingContinue = false; });
        whoText = Ui.Label(bar.transform, "", 28, Gold, new Vector2(0.5f, 1), new Vector2(0, -16), new Vector2(900, 40), f, TextAnchor.UpperCenter);
        lineText = Ui.Label(bar.transform, "", 30, Color.white, new Vector2(0.5f, 1), new Vector2(0, -62), new Vector2(1300, 110), f, TextAnchor.UpperCenter);
        hint = Ui.Label(bar.transform, "點一下／空白鍵 ▶", 20, new Color(1, 1, 1, 0.55f), new Vector2(1, 0), new Vector2(-36, 14), new Vector2(360, 30), f, TextAnchor.LowerRight);
        bar.SetActive(false);
        // 選項：畫面右邊、字幕列上方，一行一個、前面有編號（按數字鍵也能選）
        choiceBox = Ui.Rect("Choices", ui.transform, new Color(0, 0, 0, 0), new Vector2(1, 0), new Vector2(-60, BarY + BarH + 24), new Vector2(ChoiceW, 0));
        choiceBox.GetComponent<Image>().raycastTarget = false;

        fade = Ui.Rect("Fade", ui.transform, new Color(0, 0, 0, 0), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(4000, 3000)).gameObject;
        fade.GetComponent<Image>().raycastTarget = false;
    }

    void ShowBar(string who, string text)
    {
        bar.SetActive(true);
        whoText.text = who;
        lineText.text = text;
    }

    // 選項由下往上疊：最後一個貼著字幕列，第 1 個在最上面
    void ShowChoices(List<string> texts)
    {
        ClearChoices();
        Font f = DayManager.UiFont;
        float y = 0;
        for (int i = texts.Count - 1; i >= 0; i--)
        {
            int k = i;
            int lines = Mathf.Max(1, Mathf.CeilToInt(texts[i].Length / 19f));   // 一行大約 19 個字
            float h = 34 * lines + 22;
            RectTransform r = Ui.Rect("Choice", choiceBox, Color.white, new Vector2(0, 0), new Vector2(0, y), new Vector2(ChoiceW, h));
            Button b = r.gameObject.AddComponent<Button>();
            ColorBlock cb = b.colors;
            cb.normalColor = new Color(0.05f, 0.05f, 0.08f, 0.82f);
            cb.highlightedColor = cb.selectedColor = new Color(0.55f, 0.4f, 0.12f, 0.95f);
            cb.pressedColor = new Color(0.95f, 0.7f, 0.24f, 1f);
            b.colors = cb;
            b.onClick.AddListener(() => picked = k);
            RectTransform num = Ui.Rect("Number", r, Gold, new Vector2(0, 0.5f), new Vector2(14, 0), new Vector2(40, 40));
            num.GetComponent<Image>().raycastTarget = false;
            Ui.Label(num, (i + 1).ToString(), 26, Ink, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40, 40), f, TextAnchor.MiddleCenter);
            Ui.Label(r, texts[i], 26, Color.white, new Vector2(0, 0.5f), new Vector2(70, 0), new Vector2(ChoiceW - 86, h), f, TextAnchor.MiddleLeft);
            y += h + 10;
        }
        choiceBox.sizeDelta = new Vector2(ChoiceW, y);
    }

    void ClearChoices()
    {
        foreach (Transform c in choiceBox) Destroy(c.gameObject);
    }

    // 空白鍵／Enter：繼續下一句；數字鍵 1～9（主鍵盤或數字鍵盤）：選第幾個選項
    void DialogueKeys()
    {
        Keyboard k = Keyboard.current;
        if (k == null || pausePanel) return;
        if (lineWaiting && (k.spaceKey.wasPressedThisFrame || k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame)) WaitingContinue = false;
        if (!WaitingChoice || picked >= 0) return;
        ButtonControl[] digits = { k.digit1Key, k.digit2Key, k.digit3Key, k.digit4Key, k.digit5Key, k.digit6Key, k.digit7Key, k.digit8Key, k.digit9Key };
        ButtonControl[] pad = { k.numpad1Key, k.numpad2Key, k.numpad3Key, k.numpad4Key, k.numpad5Key, k.numpad6Key, k.numpad7Key, k.numpad8Key, k.numpad9Key };
        for (int i = 0; i < Mathf.Min(9, ChoiceCount); i++)
            if (digits[i].wasPressedThisFrame || pad[i].wasPressedThisFrame) { picked = i; return; }
    }

    string PlayTime => $"總遊戲時長 {(int)playTime / 60} 分 {(int)playTime % 60} 秒";

    // 小遊戲點錯：電腦螢幕右上角跳一句加油，幾秒後消失
    static readonly string[] Cheers = { "沒關係，再試一次！", "錯了才學得會，加油！", "慢慢來，你可以的！", "工程師每天都在除錯，正常的！", "深呼吸，下一個一定對！" };

    void Cheer()
    {
        cheer.text = Cheers[rng.Next(Cheers.Length)];
        cheer.gameObject.SetActive(true);
        sfx.PlayOneShot(buzz);
        cheerUntil = Time.time + 2.5f;
    }

    // 「怎麼玩」：琥珀色復古終端機（跟遊戲主色金黃一致）。左邊兩頁（簡介／操作）用箭頭翻，右邊是關卡名和「準備完成」
    static readonly Color Phosphor = new Color32(0xff, 0xc2, 0x5a, 255), Crt = new Color32(0x1a, 0x12, 0x08, 245);

    IEnumerator HowToCard(Level lv, MonitorGame g)
    {
        Now = Phase.Card;
        bool go = false;
        int page = 0;
        Font f = DayManager.UiFont;
        Vector2 mid = new Vector2(0.5f, 0.5f);
        RectTransform screen = Frame(ui.transform, Vector2.zero, new Vector2(1300, 720));
        Ui.Label(screen, "系統初始化完成，正在等待測試對象⋯⋯", 24, Phosphor, mid, new Vector2(0, 325), new Vector2(1220, 30), f, TextAnchor.MiddleLeft);
        Ui.Label(screen, $"下次測驗：{g.Title}", 40, Phosphor, mid, new Vector2(0, 278), new Vector2(1220, 56), f, TextAnchor.MiddleLeft);
        Ui.Rect("Line", screen, Phosphor, mid, new Vector2(0, 240), new Vector2(1220, 3));

        RectTransform left = Frame(screen, new Vector2(-280, -60), new Vector2(620, 520));
        Text tab = Ui.Label(left, "", 36, Phosphor, mid, new Vector2(0, 218), new Vector2(560, 50), f, TextAnchor.MiddleLeft);
        Ui.Rect("Line", left, Phosphor, mid, new Vector2(0, 186), new Vector2(614, 3));
        Text body = Ui.Label(left, "", 38, Phosphor, mid, new Vector2(0, -10), new Vector2(560, 370), f, TextAnchor.UpperLeft);
        body.resizeTextForBestFit = true; body.resizeTextMinSize = 16; body.resizeTextMaxSize = 38;   // 說明太長就自動縮小，不超出框
        Ui.Rect("Line", left, Phosphor, mid, new Vector2(0, -205), new Vector2(614, 3));
        Text pageNo = Ui.Label(left, "", 24, Phosphor, mid, new Vector2(-110, -232), new Vector2(340, 40), f, TextAnchor.MiddleLeft);
        void Show()
        {
            tab.text = page == 0 ? "簡介" : "操作";
            body.text = "＞" + (page == 0 ? g.HowTo : g.Controls).Replace("\n", "\n\n＞");   // 全形＞後面不留空白：半形空白會被當成換行點，整句被擠到下一行
            pageNo.text = $"頁次：{page + 1} / 2";
        }
        Ui.Button(left, "◀", Crt, Phosphor, new Vector2(180, -232), new Vector2(70, 40), f, () => { page = 0; Show(); });
        Ui.Button(left, "▶", Crt, Phosphor, new Vector2(260, -232), new Vector2(70, 40), f, () => { page = 1; Show(); });
        Show();

        Ui.Label(screen, $"關卡 {lv.id}", 30, Phosphor, mid, new Vector2(360, 160), new Vector2(460, 40), f, TextAnchor.MiddleLeft);
        Ui.Label(screen, lv.name, 34, Phosphor, mid, new Vector2(360, 110), new Vector2(460, 50), f, TextAnchor.MiddleLeft);
        Ui.Label(screen, $"限時 {lv.seconds:0} 秒", 30, Phosphor, mid, new Vector2(360, 55), new Vector2(460, 40), f, TextAnchor.MiddleLeft);
        Ui.Rect("Ready Frame", screen, Phosphor, mid, new Vector2(360, -120), new Vector2(460, 110));
        Ui.Button(screen, "準 備 完 成", Crt, Phosphor, new Vector2(360, -120), new Vector2(450, 100), f, () => go = true).GetComponentInChildren<Text>().fontSize = 40;

        WaitingContinue = true;
        while (!go && WaitingContinue) yield return null;
        WaitingContinue = false;
        Destroy(screen.parent.gameObject);
    }

    // 框：外面一層亮琥珀當邊線，回傳裡面的深色底（子物件放這裡）
    static RectTransform Frame(Transform parent, Vector2 pos, Vector2 size)
    {
        RectTransform border = Ui.Rect("Frame", parent, Phosphor, new Vector2(0.5f, 0.5f), pos, size);
        return Ui.Rect("Inside", border, Crt, new Vector2(0.5f, 0.5f), Vector2.zero, size - new Vector2(6, 6));
    }

    // 大卡片：標題＋一段文字＋一或兩顆按鈕（第二顆按鈕給「跳過」用）
    IEnumerator Card(string title, string body, string button, Action after = null, string button2 = null, Action click1 = null, Action click2 = null)
    {
        Phase was = Now;
        if (Now != Phase.Result && Now != Phase.Ending) Now = Phase.Card;
        bool go = false;
        GameObject card = Ui.Rect("Card", ui.transform, new Color(0.07f, 0.07f, 0.09f, 0.9f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1100, 660)).gameObject;
        Ui.Label(card.transform, title, 44, Gold, new Vector2(0.5f, 1), new Vector2(0, -40), new Vector2(1000, 60), DayManager.TitleFont, TextAnchor.UpperCenter);
        Text text = Ui.Label(card.transform, body, 40, Color.white, new Vector2(0.5f, 1), new Vector2(0, -125), new Vector2(980, 400), DayManager.UiFont, TextAnchor.UpperLeft);
        text.resizeTextForBestFit = true; text.resizeTextMinSize = 18; text.resizeTextMaxSize = 40;   // 結局的字比較多：太長就自動縮小，不壓到按鈕
        float x = button2 == null ? 0 : -200;
        Ui.Button(card.transform, button, Gold, Ink, new Vector2(x, -260), new Vector2(360, 80), DayManager.UiFont, () => { click1?.Invoke(); go = true; });
        if (button2 != null) Ui.Button(card.transform, button2, new Color(1, 1, 1, 0.85f), Ink, new Vector2(200, -260), new Vector2(360, 80), DayManager.UiFont, () => { click2?.Invoke(); go = true; });
        WaitingContinue = true;
        while (!go && WaitingContinue) yield return null;
        WaitingContinue = false;
        Destroy(card);
        after?.Invoke();
    }

    IEnumerator Fade(float to)
    {
        Image img = fade.GetComponent<Image>();
        float from = img.color.a;
        for (float t = 0; t < 1; t += Time.deltaTime / 0.5f)
        {
            img.color = new Color(0, 0, 0, Mathf.Lerp(from, to, t));
            yield return null;
        }
        img.color = new Color(0, 0, 0, to);
    }
}
