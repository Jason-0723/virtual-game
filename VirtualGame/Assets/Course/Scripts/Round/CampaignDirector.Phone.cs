using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 手機聊天畫面：下班後主管、家人、朋友傳訊息都在這支手機上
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
        if (!phone)
        {
            phone = Ui.Rect("Phone", ui.transform, new Color(0.08f, 0.08f, 0.1f, 0.96f), new Vector2(0, 0.5f), new Vector2(60, 110), new Vector2(PhoneW, PhoneH));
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
        bubbles.Clear();
    }

    RectTransform Bubble(string text, bool mine)
    {
        float h = 30 * Mathf.Ceil(text.Length / 10f) + 16;   // 一行大約 10 個字
        RectTransform b = Ui.Rect("Bubble", phoneContent, mine ? new Color(0.36f, 0.72f, 0.4f) : new Color(1, 1, 1, 0.16f), new Vector2(mine ? 1 : 0, 1), new Vector2(mine ? -14 : 14, -phoneY), new Vector2(260, h));
        b.GetComponent<Image>().raycastTarget = false;
        Ui.Label(b, text, 22, Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(240, h - 10), DayManager.UiFont, TextAnchor.MiddleLeft);
        phoneY += h + 10;
        bubbles.Add(b);
        phoneContent.anchoredPosition = new Vector2(0, Mathf.Max(0, phoneY - PhoneBodyH));   // 超出手機畫面就往上捲
        return b;
    }

    // 對方傳一則訊息：先「輸入中⋯」，再出現泡泡，字幕列同時顯示這句（點一下繼續）
    IEnumerator PhoneSay(string from, string text)
    {
        RectTransform typing = Bubble("輸入中⋯", false);
        yield return new WaitForSeconds(0.5f);
        phoneY -= typing.sizeDelta.y + 10;
        bubbles.Remove(typing);
        Destroy(typing.gameObject);
        sfx.PlayOneShot(click);
        Bubble(text, false);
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
}
