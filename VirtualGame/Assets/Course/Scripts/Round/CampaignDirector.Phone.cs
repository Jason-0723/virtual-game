using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 手機聊天畫面：下班後主管、家人、朋友傳訊息都在這支手機上
// 上班時同事、主管找你也是傳到手機的「工作群組」，鏡頭固定在你的右後上方，不會在人之間切來切去
// 手機貼在畫面左邊（右邊留給選項），訊息太多會自動往上捲；對方回覆前會先跳「輸入中⋯」
public partial class CampaignDirector
{
    const float PhoneW = 360, PhoneH = 540, PhoneBodyH = 460;
    RectTransform phone, phoneContent;
    Text phoneHead;
    float phoneY;   // 下一個泡泡要放的位置（從聊天室最上面往下算）
    readonly List<RectTransform> bubbles = new List<RectTransform>();

    // 打開手機（已經開著就換聊天室：換抬頭、清掉舊訊息）
    void PhoneOpen(string from, string time)
    {
        sfx.PlayOneShot(ProceduralAudio.Ding());
        Cut(phoneCam, null);
        PhoneProp(true);
        if (!phone)
        {
            phone = Ui.Rect("Phone", ui.transform, new Color(0.08f, 0.08f, 0.1f, 0.96f), new Vector2(0, 0.5f), new Vector2(60, 60), new Vector2(PhoneW, PhoneH));
            phone.GetComponent<Image>().raycastTarget = false;
            phoneHead = Ui.Label(phone, "", 24, Gold, new Vector2(0.5f, 1), new Vector2(0, -14), new Vector2(PhoneW - 30, 36), DayManager.UiFont, TextAnchor.UpperCenter);
            Ui.Rect("Line", phone, new Color(1, 1, 1, 0.2f), new Vector2(0.5f, 1), new Vector2(0, -58), new Vector2(PhoneW - 20, 2)).GetComponent<Image>().raycastTarget = false;
            RectTransform body = Ui.Rect("Body", phone, new Color(0, 0, 0, 0), new Vector2(0.5f, 1), new Vector2(0, -66), new Vector2(PhoneW, PhoneBodyH));
            body.GetComponent<Image>().raycastTarget = false;
            body.gameObject.AddComponent<RectMask2D>();   // 捲上去的舊訊息切掉，不會跑出手機
            phoneContent = Ui.Rect("Content", body, new Color(0, 0, 0, 0), new Vector2(0.5f, 1), Vector2.zero, new Vector2(PhoneW, 0));
            phoneContent.GetComponent<Image>().raycastTarget = false;
        }
        phoneHead.text = $"{from}　　{time}";
        foreach (RectTransform b in bubbles) Destroy(b.gameObject);
        bubbles.Clear();
        phoneY = 10;
        phoneContent.anchoredPosition = Vector2.zero;
    }

    void PhoneClose()
    {
        if (phone) Destroy(phone.gameObject);
        phone = null;
        PhoneProp(false);
        bubbles.Clear();
    }

    RectTransform Bubble(string text, bool mine, string name = null)
    {
        float h = 30 * Mathf.Ceil(text.Length / 10f) + 16;   // 一行大約 10 個字
        if (name != null) { h += 28; text = $"<color=#F2B33D><size=18>{name}</size></color>\n{text}"; }   // 群組裡每則訊息標上是誰傳的
        RectTransform b = Ui.Rect("Bubble", phoneContent, mine ? new Color(0.36f, 0.72f, 0.4f) : new Color(1, 1, 1, 0.16f), new Vector2(mine ? 1 : 0, 1), new Vector2(mine ? -14 : 14, -phoneY), new Vector2(260, h));
        b.GetComponent<Image>().raycastTarget = false;
        Ui.Label(b, text, 22, Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(240, h - 10), DayManager.UiFont, TextAnchor.MiddleLeft);
        phoneY += h + 10;
        bubbles.Add(b);
        phoneContent.anchoredPosition = new Vector2(0, Mathf.Max(0, phoneY - PhoneBodyH));   // 超出手機畫面就往上捲
        return b;
    }

    // 對方傳一則訊息：先「輸入中⋯」，再出現泡泡，字幕列同時顯示這句（點一下繼續）
    IEnumerator PhoneSay(string from, string text, bool group = false)
    {
        RectTransform typing = Bubble("輸入中⋯", false);
        yield return new WaitForSeconds(0.5f);
        phoneY -= typing.sizeDelta.y + 10;
        bubbles.Remove(typing);
        Destroy(typing.gameObject);
        sfx.PlayOneShot(click);
        Bubble(text, false, group ? from : null);
        Emote(player, Guess(text));   // 看到訊息的反應
        yield return Line(from, text);
    }

    // 你回的訊息：選完就直接送出，不用再按繼續
    // 「（已讀不回）」這種括號開頭的不是訊息，是你的動作：只出現在字幕列
    IEnumerator PhoneMine(string text)
    {
        if (text.StartsWith("（")) { yield return Line("你", text); yield break; }
        bar.SetActive(false);
        Bubble(text, true);
        yield return new WaitForSeconds(0.4f);
    }

    // levels.json 裡寫給主管的台詞：主管的話變成訊息，「（⋯⋯）」開頭的是你的內心話，只出現在字幕列
    IEnumerator PhoneLines(string from, Say[] lines)
    {
        if (lines == null) yield break;
        foreach (Say s in lines)
        {
            if (!Allowed(s.ifFlag, s.notFlag)) continue;
            if (s.who == "you") yield return PhoneMine(s.text);
            else if (s.who == "boss") yield return PhoneSay(from, s.text);
            else yield return Line(Name(s.who), s.text);
            trust = Mathf.Clamp(trust + s.trust, 0, 100);
        }
    }

    // ───── 上班時間的對話：都在「工作群組」裡 ─────
    bool InGroupChat => !interviewing && !scamMode && Now == Phase.Talk;

    IEnumerator GroupSay(string name, string text)
    {
        if (text.StartsWith("（")) { yield return Line(name, text); yield break; }   // 「（指著便利貼）」這種是動作，不是訊息
        if (!phone) PhoneOpen("火箭外送・工作群組", office.ClockText);
        yield return PhoneSay(name, text, group: true);
    }

    // 你手上的手機（3D）：拿在兩手中間、螢幕朝向你的臉
    Transform phoneProp;
    void PhoneProp(bool on)
    {
        if (on && !phoneProp)
        {
            phoneProp = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            phoneProp.name = "Phone (prop)";
            Destroy(phoneProp.GetComponent<Collider>());
            phoneProp.localScale = new Vector3(0.075f, 0.008f, 0.15f);
            GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(glow.GetComponent<Collider>());
            glow.transform.SetParent(phoneProp, false);
            glow.transform.localPosition = new Vector3(0, 0.6f, 0);
            glow.transform.localScale = new Vector3(0.9f, 0.2f, 0.92f);
            // 借場景裡現成的螢幕材質（打包時不用另外找 Shader）
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r.name == "Screen") glow.GetComponent<Renderer>().sharedMaterial = r.sharedMaterial;
                if (r.name == "Monitor") phoneProp.GetComponent<Renderer>().sharedMaterial = r.sharedMaterial;
            }
        }
        if (phoneProp) phoneProp.gameObject.SetActive(on);
    }

    void PhonePropFollow()
    {
        if (!phoneProp || !phoneProp.gameObject.activeSelf) return;
        // 坐著打字的姿勢手在鍵盤上，所以手機直接舉在胸前、臉的前下方（不然會平躺在桌上）
        Transform head = player.GetBoneTransform(HumanBodyBones.Head);
        Vector3 pos = head.position + player.transform.forward * 0.3f + Vector3.down * 0.3f;
        phoneProp.position = pos;
        Vector3 up = (head.position - pos).normalized;   // 螢幕（方塊的上面）朝向臉
        phoneProp.rotation = Quaternion.LookRotation(Vector3.Cross(player.transform.right, up), up);
    }
}
