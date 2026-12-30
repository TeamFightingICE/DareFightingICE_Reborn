// Fighthud.cs

using DFIR.Core.Sim;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DFIR.Game
{
    public sealed class FightHud
    {
        const float BarWidth = 760f, BarHeight = 38f;

        public readonly Canvas Canvas;
        readonly RectTransform[] fill = new RectTransform[2];
        readonly RectTransform[] trail = new RectTransform[2];
        readonly float[] trailValue = { 1f, 1f };
        readonly Image[,] pips = new Image[2, SimConstants.RoundsPerMatch];
        readonly TextMeshProUGUI[,] pipText = new TextMeshProUGUI[2, SimConstants.RoundsPerMatch];
        readonly TextMeshProUGUI[] combo = new TextMeshProUGUI[2];
        readonly RectTransform[] meterFill = new RectTransform[2];
        readonly Image[] meterFillImage = new Image[2];
        readonly TextMeshProUGUI[] meterText = new TextMeshProUGUI[2];
        readonly int[] shownMeter = { -1, -1 };

        readonly RectTransform[] meterTick = new RectTransform[2];
        readonly TextMeshProUGUI timer, round, announcer, info, status, panel;
        readonly Image dimmer;
        int shownSeconds = -1, shownRound = -1;
        readonly int[] shownCombo = new int[2];
        FightAnnouncement shownCue = (FightAnnouncement)255;
        int shownCueRound = -1;

        public bool Training;

        public FightHud(Transform parent, string p1Name, string p2Name)
        {
            Canvas = UiKit.CreateCanvas("FightHud", parent, 10);
            Transform c = Canvas.transform;

            for (int p = 0; p < 2; p++)
            {
                float side = p == 0 ? -1f : 1f;
                var anchor = new Vector2(0.5f, 1f);
                float cx = side * (BarWidth * 0.5f + 90f);
                UiKit.CreateImage("BarFrame" + p, c, new Color(0, 0, 0, 0.75f), anchor, new Vector2(cx, -60f), new Vector2(BarWidth + 8f, BarHeight + 8f));
                var back = UiKit.CreateImage("BarBack" + p, c, new Color(0.2f, 0.05f, 0.05f, 1f), anchor, new Vector2(cx, -60f), new Vector2(BarWidth, BarHeight));
                trail[p] = Bar(back.transform, "Trail", new Color(0.9f, 0.15f, 0.1f), p);
                fill[p] = Bar(back.transform, "Fill", new Color(1f, 0.85f, 0.2f), p);
                var name = UiKit.CreateText("Name" + p, c, p == 0 ? p1Name : p2Name, 34, anchor,
                                            new Vector2(cx, -108f), new Vector2(BarWidth, 44f),
                                            p == 0 ? TextAlignmentOptions.Left : TextAlignmentOptions.Right);
                name.color = Color.black;

                for (int r = 0; r < SimConstants.RoundsPerMatch; r++)
                {
                    float px = side * (130f + r * 46f);
                    pips[p, r] = UiKit.CreateImage($"Pip{p}{r}", c, new Color(0.1f, 0.1f, 0.12f, 0.9f), anchor, new Vector2(px, -112f), new Vector2(38f, 38f));
                    pipText[p, r] = UiKit.CreateText($"PipText{p}{r}", pips[p, r].transform, "", 26, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(38f, 38f));
                }

                combo[p] = UiKit.CreateText("Combo" + p, c, "", 56, new Vector2(p == 0 ? 0f : 1f, 0.62f),
                                            new Vector2(side * -260f, 0f), new Vector2(480f, 140f));
                combo[p].color = UiKit.Gold;

                const float MeterWidth = 420f;
                var meterAnchor = new Vector2(0.5f, 1f);
                float mx = side * (BarWidth + 90f - MeterWidth * 0.5f);
                UiKit.CreateImage("MeterFrame" + p, c, new Color(0, 0, 0, 0.75f), meterAnchor, new Vector2(mx, -150f), new Vector2(MeterWidth + 8f, 26f));
                var meterBack = UiKit.CreateImage("MeterBack" + p, c, new Color(0.08f, 0.1f, 0.18f, 1f), meterAnchor, new Vector2(mx, -150f), new Vector2(MeterWidth, 18f));
                meterFill[p] = Bar(meterBack.transform, "MeterFill", new Color(0.3f, 0.6f, 1f), p);
                meterFillImage[p] = meterFill[p].GetComponent<Image>();

                meterTick[p] = UiKit.CreateImage("MeterTick" + p, meterBack.transform, new Color(1f, 1f, 1f, 0.7f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(3f, 22f)).rectTransform;
                meterText[p] = UiKit.CreateText("MeterText" + p, c, "", 24, meterAnchor,
                                                new Vector2(side * (BarWidth + 90f - MeterWidth - 120f), -150f), new Vector2(220f, 32f),
                                                p == 0 ? TextAlignmentOptions.Right : TextAlignmentOptions.Left);
                meterText[p].color = Color.black;
            }

            UiKit.CreateImage("TimerBack", c, new Color(0, 0, 0, 0.75f), new Vector2(0.5f, 1f), new Vector2(0, -66f), new Vector2(140f, 100f));
            timer = UiKit.CreateText("Timer", c, "60", 84, new Vector2(0.5f, 1f), new Vector2(0, -66f), new Vector2(140f, 100f));
            round = UiKit.CreateText("Round", c, "", 26, new Vector2(0.5f, 1f), new Vector2(0, -136f), new Vector2(200f, 36f));
            round.color = UiKit.Dim;

            dimmer = UiKit.CreateFullscreenImage("Dimmer", c, new Color(0, 0, 0, 0.6f));
            dimmer.enabled = false;

            announcer = UiKit.CreateText("Announcer", c, "", 130, new Vector2(0.5f, 0.5f), new Vector2(0, 120f), new Vector2(1800f, 360f));
            announcer.textWrappingMode = TextWrappingModes.Normal;
            announcer.color = UiKit.Gold;

            status = UiKit.CreateText("Status", c, "", 40, new Vector2(0.5f, 0.5f), new Vector2(0, 315f), new Vector2(1800f, 60f));
            status.textWrappingMode = TextWrappingModes.Normal;
            Shrink(status, 20f);

            panel = UiKit.CreateText("Panel", c, "", 40, new Vector2(0.5f, 0.5f), new Vector2(0, 70f), new Vector2(1700f, 400f));
            panel.textWrappingMode = TextWrappingModes.Normal;
            Shrink(panel, 16f);
            info = UiKit.CreateText("Info", c, "", 26, new Vector2(0.5f, 0f), new Vector2(0, 40f), new Vector2(1880f, 60f));
            info.color = UiKit.Dim;
        }

        static RectTransform Bar(Transform parent, string name, Color color, int player)
        {
            var img = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
            img.transform.SetParent(parent, false);
            img.color = color;
            img.raycastTarget = false;
            var rt = img.rectTransform;
            rt.pivot = new Vector2(player == 0 ? 0f : 1f, 0.5f);
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }
        static void SetBar(RectTransform rt, int player, float value)
        {
            value = Mathf.Clamp01(value);
            if (player == 0) { rt.anchorMin = new Vector2(0f, 0f); rt.anchorMax = new Vector2(value, 1f); }
            else { rt.anchorMin = new Vector2(1f - value, 0f); rt.anchorMax = new Vector2(1f, 1f); }
        }

        public void Render(GameState s, float dt)
        {
            for (int p = 0; p < 2; p++)
            {
                var f = s.Fighters[p];
                float hp = s.StartHealth > 0 ? f.Health / (float)s.StartHealth : 0f;
                SetBar(fill[p], p, hp);
                if (hp > trailValue[p]) trailValue[p] = hp;
                else if (f.HitstunRemaining == 0 && f.Action != FighterAction.Launched && f.Action != FighterAction.BeingThrown)
                    trailValue[p] = Mathf.MoveTowards(trailValue[p], hp, dt * 0.6f);   // waits for the end of the combo (juggles too)
                SetBar(trail[p], p, trailValue[p]);

                for (int r = 0; r < SimConstants.RoundsPerMatch; r++)
                {
                    Outcome o = s.RoundWinners[r];
                    Color col; string txt;
                    if (o == Outcome.None) { col = new Color(0.1f, 0.1f, 0.12f, 0.9f); txt = ""; }
                    else if (o == Outcome.Draw) { col = new Color(0.45f, 0.45f, 0.5f, 1f); txt = "D"; }
                    else if ((o == Outcome.P1) == (p == 0)) { col = UiKit.Gold; txt = "W"; }
                    else { col = new Color(0.25f, 0.05f, 0.05f, 1f); txt = "L"; }
                    if (r == s.RoundIndex && o == Outcome.None && s.Phase != MatchPhase.MatchOver && s.Phase != MatchPhase.Finished)
                        col = new Color(0.3f, 0.3f, 0.35f, 1f);
                    pips[p, r].color = col;
                    UiKit.SetText(pipText[p, r], txt);
                    pipText[p, r].color = txt == "W" ? Color.black : Color.white;
                }

                int meter = f.Meter;
                if (meter != shownMeter[p])
                {
                    shownMeter[p] = meter;
                    int cost = Characters.Get(f.CharacterId).GetMove(DFIMoves.Super).MeterCost;
                    SetBar(meterFill[p], p, meter / (float)SimConstants.MaxMeter);
                    float at = cost / (float)SimConstants.MaxMeter;
                    if (p == 1) at = 1f - at; // P2's bar fills from the right
                    meterTick[p].anchorMin = meterTick[p].anchorMax = new Vector2(at, 0.5f);
                    bool ready = cost > 0 && meter >= cost;
                    meterFillImage[p].color = ready ? UiKit.Gold : new Color(0.3f, 0.6f, 1f);
                    meterText[p].text = ready ? "SUPER READY  " + meter : "METER  " + meter;
                    meterText[p].color = Color.black;
                }

                int hits = s.ComboCountFor(p);
                if (hits != shownCombo[p])
                {
                    shownCombo[p] = hits;
                    combo[p].text = hits >= 2 ? hits + " HITS" : "";
                }
            }
            int secs = Training ? -2 : s.RemainingSeconds;
            if (secs != shownSeconds) { shownSeconds = secs; timer.text = Training ? "--" : secs.ToString(); }
            timer.color = !Training && secs <= 10 && s.Phase == MatchPhase.Fighting ? new Color(1f, 0.35f, 0.3f) : Color.white;
            if (s.RoundIndex != shownRound)
            {
                shownRound = s.RoundIndex;
                round.text = Training ? "TRAINING" : "ROUND " + (s.RoundIndex + 1) + "/" + SimConstants.RoundsPerMatch;
            }

            FightAnnouncement announcement = s.Announcement;
            if (announcement != shownCue || s.RoundIndex != shownCueRound)
            {
                shownCue = announcement;
                shownCueRound = s.RoundIndex;
                announcer.text = AnnouncerText(s, announcement);
                announcer.fontSize = announcement == FightAnnouncement.MatchWinner ? 96 : 130;
            }
        }

        static string AnnouncerText(GameState s, FightAnnouncement announcement)
        {
            switch (announcement)
            {
                case FightAnnouncement.RoundStart: return s.RoundIndex == SimConstants.RoundsPerMatch - 1 ? "FINAL ROUND" : "ROUND " + (s.RoundIndex + 1);
                case FightAnnouncement.Fight: return "FIGHT!";
                case FightAnnouncement.KO: return "K.O.";
                case FightAnnouncement.DoubleKO: return "DOUBLE K.O.";
                case FightAnnouncement.TimeOver: return "TIME";
                case FightAnnouncement.RoundWinner: return WinnerText(s.RoundWinners[s.RoundIndex]);
                case FightAnnouncement.MatchWinner:
                    return "MATCH OVER\n" + WinnerText(s.MatchWinner) + "  " + s.RoundWins[0] + " - " + s.RoundWins[1];
                default: return "";
            }
        }

        public static string WinnerText(Outcome o)
        {
            switch (o)
            {
                case Outcome.P1: return "PLAYER 1 WINS";
                case Outcome.P2: return "PLAYER 2 WINS";
                case Outcome.Draw: return "DRAW";
                default: return "";
            }
        }
        public void SnapTrails() => trailValue[0] = trailValue[1] = 0f;
        public void SetInfo(string text) => UiKit.SetText(info, text ?? "");
        public void SetStatus(string text, Color color)
        {
            UiKit.SetText(status, text ?? "");
            status.color = color;
        }
        public void SetPanel(string text, Color color)
        {
            UiKit.SetText(panel, text ?? "");
            panel.color = color;
        }

        static void Shrink(TextMeshProUGUI t, float min)
        {
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = min;
            t.enableAutoSizing = true;
        }

        public void SetDimmed(bool dimmed) => dimmer.enabled = dimmed;

        public void HideAnnouncer(bool hide) => announcer.enabled = !hide;
    }
}