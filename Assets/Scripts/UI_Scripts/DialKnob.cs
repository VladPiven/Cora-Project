using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Cora.UI
{
    /// <summary>
    /// Кругла крутилка поверх елемента UXML (годинник часу доби або компас напряму сонця), малюється Painter2D.
    /// Потягнути — задати значення вручну (кут від центру: 0 — вгорі, за годинниковою); клік без перетягування —
    /// назад до автоматичного. Вигляд: автоматично — стрілка приглушена, вручну — темна з кільцем.
    /// </summary>
    internal sealed class DialKnob
    {
        public enum Kind { Clock, Compass }

        private readonly VisualElement _el;
        private readonly Kind _kind;
        /// <summary>Кут стрілки на циферблаті, ° (0 — вгорі, за годинниковою).</summary>
        public Func<float> HandAngle;
        /// <summary>Компас: кут півночі світу на циферблаті (циферблат повернутий за камерою).</summary>
        public Func<float> NorthAngle;
        public Func<bool> Manual;
        /// <summary>На кінці стрілки — місяць (ніч), а не сонце.</summary>
        public Func<bool> MoonIcon;
        /// <summary>Перетягування: кут під пальцем, ° (0 — вгорі, за годинниковою).</summary>
        public Action<float> Dragged;
        public Action Reset;

        private bool _down, _dragging;
        private Vector2 _start;
        private float _drawnHand = float.NaN, _drawnNorth = float.NaN;
        private bool _drawnManual, _drawnMoon;

        private static readonly Color Ink = new Color32(0x1F, 0x1F, 0x22, 0xFF);
        private static readonly Color Ink2 = new Color32(0x6E, 0x6E, 0x73, 0xFF);
        private static readonly Color Ink3 = new Color32(0xA8, 0xA8, 0xAD, 0xFF);
        private static readonly Color Face = new Color(250f / 255f, 250f / 255f, 248f / 255f, 0.85f);
        private static readonly Color Rim = new Color(0f, 0f, 0f, 0.08f);
        private static readonly Color SunOn = new Color32(0xF0, 0xB1, 0x3C, 0xFF);
        private static readonly Color SunOff = new Color32(0xE6, 0xCF, 0x9C, 0xFF);
        private static readonly Color Dusk = new Color(0.95f, 0.55f, 0.25f, 0.35f);
        private static readonly Color NorthRed = new Color32(0xB4, 0x44, 0x2C, 0xFF);
        private static readonly Color DayFace = new Color(1f, 0.97f, 0.88f, 0.92f);
        private static readonly Color NightFace = new Color(0.13f, 0.16f, 0.27f, 0.92f);
        private static readonly Color NightTick = new Color(0.75f, 0.8f, 0.95f, 0.8f);
        private static readonly Color MoonCol = new Color32(0xE4, 0xE8, 0xF4, 0xFF);
        private static readonly Color Rose = new Color(0f, 0f, 0f, 0.07f);

        public DialKnob(VisualElement el, Kind kind)
        {
            _el = el;
            _kind = kind;
            _el.generateVisualContent += Draw;
            _el.RegisterCallback<PointerDownEvent>(OnDown);
            _el.RegisterCallback<PointerMoveEvent>(OnMove);
            _el.RegisterCallback<PointerUpEvent>(OnUp);
            _el.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
        }

        public void Dispose()
        {
            _el.generateVisualContent -= Draw;
            _el.UnregisterCallback<PointerDownEvent>(OnDown);
            _el.UnregisterCallback<PointerMoveEvent>(OnMove);
            _el.UnregisterCallback<PointerUpEvent>(OnUp);
            _el.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
        }

        /// <summary>Перемалювати, якщо стрілка / північ / режим змінились (викликати щокадру).</summary>
        public void Refresh()
        {
            float h = HandAngle != null ? HandAngle() : 0f;
            float n = NorthAngle != null ? NorthAngle() : 0f;
            bool m = Manual != null && Manual();
            bool mo = MoonIcon != null && MoonIcon();
            if (Mathf.Abs(Mathf.DeltaAngle(h, _drawnHand)) < 0.2f && Mathf.Abs(Mathf.DeltaAngle(n, _drawnNorth)) < 0.2f && m == _drawnManual
                && mo == _drawnMoon && !float.IsNaN(_drawnHand)) return;
            _drawnHand = h; _drawnNorth = n; _drawnManual = m; _drawnMoon = mo;
            _el.MarkDirtyRepaint();
        }

        private float AngleAt(Vector2 local)
        {
            Vector2 d = local - _el.contentRect.center;
            return Mathf.Atan2(d.x, -d.y) * Mathf.Rad2Deg;     // UI: y униз; 0 — вгорі, за годинниковою
        }

        private void OnDown(PointerDownEvent e)
        {
            if (e.button != 0) return;
            _down = true;
            _dragging = false;
            _start = e.localPosition;
            _el.CapturePointer(e.pointerId);
            _el.AddToClassList("dial--pressed");
            e.StopPropagation();
        }

        private void OnMove(PointerMoveEvent e)
        {
            if (!_down || !_el.HasPointerCapture(e.pointerId)) return;
            Vector2 p = e.localPosition;
            if (!_dragging && (p - _start).magnitude > 4f) _dragging = true;
            if (_dragging) Dragged?.Invoke(AngleAt(p));
            e.StopPropagation();
        }

        private void OnUp(PointerUpEvent e)
        {
            if (!_down) return;
            if (_el.HasPointerCapture(e.pointerId)) _el.ReleasePointer(e.pointerId);
            if (!_dragging) Reset?.Invoke();                     // клік — назад до автоматичного
            _down = false;
            _dragging = false;
            _el.RemoveFromClassList("dial--pressed");
            e.StopPropagation();
        }

        private void OnCaptureOut(PointerCaptureOutEvent e)
        {
            _down = false;
            _dragging = false;
            _el.RemoveFromClassList("dial--pressed");
        }

        private static Vector2 Dir(float deg)
        {
            float r = deg * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), -Mathf.Cos(r));
        }

        private void Draw(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            Rect r = _el.contentRect;
            if (r.width < 4f || r.height < 4f) return;
            Vector2 c = r.center;
            float R = Mathf.Min(r.width, r.height) * 0.5f - 1f;
            bool manual = Manual != null && Manual();
            bool moon = MoonIcon != null && MoonIcon();
            float hand = HandAngle != null ? HandAngle() : 0f;
            p.lineCap = LineCap.Round;

            if (_kind == Kind.Clock)
            {
                // Добовий циферблат (24 год): верхня половина — день (6…18, полудень угорі), нижня — ніч (північ унизу).
                p.fillColor = DayFace;
                p.BeginPath(); p.MoveTo(c); p.Arc(c, R, 180f, 360f); p.ClosePath(); p.Fill();
                p.fillColor = NightFace;
                p.BeginPath(); p.MoveTo(c); p.Arc(c, R, 0f, 180f); p.ClosePath(); p.Fill();
                // Зірочки на нічній половині.
                p.fillColor = NightTick;
                for (int i = 0; i < 5; i++)
                {
                    Vector2 q = c + Dir(130f + i * 25f) * (R * (i % 2 == 0 ? 0.55f : 0.4f));
                    p.BeginPath(); p.Arc(q, 0.9f, 0f, 360f); p.ClosePath(); p.Fill();
                }
                // Поділки: кожні 3 год довші; 6 / 12 / 18 / 24 — найдовші.
                for (int i = 0; i < 24; i++)
                {
                    float a = i * 15f;
                    Vector2 d = Dir(a);
                    bool nightSide = Vector2.Dot(d, Vector2.up) > 0.01f;          // UI: y униз — нижня половина
                    float len = i % 6 == 0 ? 6f : i % 3 == 0 ? 4f : 2f;
                    p.strokeColor = nightSide ? NightTick : (i % 6 == 0 ? Ink2 : Ink3);
                    p.lineWidth = i % 3 == 0 ? 1.5f : 1f;
                    p.BeginPath(); p.MoveTo(c + d * (R - 3f)); p.LineTo(c + d * (R - 3f - len)); p.Stroke();
                }
            }
            else
            {
                // Компас: світла картушка з чотирипроменевою «розою», поділки румбів, північ — червоним.
                p.fillColor = Face;
                p.BeginPath(); p.Arc(c, R, 0f, 360f); p.ClosePath(); p.Fill();
                float north = NorthAngle != null ? NorthAngle() : 0f;
                p.fillColor = Rose;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 d = Dir(north + i * 90f), sd = Dir(north + i * 90f + 90f);
                    p.BeginPath();
                    p.MoveTo(c + d * (R * 0.78f));
                    p.LineTo(c + sd * (R * 0.16f));
                    p.LineTo(c - sd * (R * 0.16f));
                    p.ClosePath(); p.Fill();
                }
                for (int i = 0; i < 16; i++)
                {
                    Vector2 d = Dir(north + i * 22.5f);
                    float len = i % 4 == 0 ? 6f : i % 2 == 0 ? 4f : 2f;
                    p.strokeColor = i % 4 == 0 ? Ink2 : Ink3;
                    p.lineWidth = i % 4 == 0 ? 1.5f : 1f;
                    p.BeginPath(); p.MoveTo(c + d * (R - 3f)); p.LineTo(c + d * (R - 3f - len)); p.Stroke();
                }
                Vector2 nd = Dir(north), ns = new Vector2(-nd.y, nd.x);
                p.fillColor = NorthRed;
                p.BeginPath();
                p.MoveTo(c + nd * (R - 2f));
                p.LineTo(c + nd * (R - 11f) + ns * 4f);
                p.LineTo(c + nd * (R - 11f) - ns * 4f);
                p.ClosePath(); p.Fill();
            }

            // Обідок: вручну — темний і товщий.
            p.strokeColor = manual ? Ink : Rim;
            p.lineWidth = manual ? 2f : 1f;
            p.BeginPath(); p.Arc(c, R - (manual ? 1f : 0.5f), 0f, 360f); p.ClosePath(); p.Stroke();

            // Стрілка й джерело світла на кінці.
            Vector2 hd = Dir(hand);
            float tip = R * 0.6f;
            if (_kind == Kind.Clock)
            {
                p.strokeColor = manual ? Ink : Ink2;
                p.lineWidth = 2f;
                p.BeginPath(); p.MoveTo(c); p.LineTo(c + hd * tip); p.Stroke();
            }
            else
            {
                // Стрілка компаса — витягнутий ромб до світила, хвіст коротший.
                Vector2 hs = new Vector2(-hd.y, hd.x);
                p.fillColor = manual ? Ink : Ink2;
                p.BeginPath();
                p.MoveTo(c + hd * tip);
                p.LineTo(c + hs * 3f);
                p.LineTo(c - hd * (R * 0.3f));
                p.LineTo(c - hs * 3f);
                p.ClosePath(); p.Fill();
            }
            DrawLight(p, c + hd * tip, moon, manual);
            p.fillColor = manual ? Ink : Ink2;
            p.BeginPath(); p.Arc(c, 2.5f, 0f, 360f); p.ClosePath(); p.Fill();
        }

        /// <summary>Сонце (диск із променями) або місяць (серп).</summary>
        private static void DrawLight(Painter2D p, Vector2 at, bool moon, bool manual)
        {
            const float rr = 5.5f;
            if (!moon)
            {
                p.strokeColor = manual ? SunOn : SunOff;
                p.lineWidth = 1.2f;
                for (int i = 0; i < 8; i++)
                {
                    Vector2 d = Dir(i * 45f);
                    p.BeginPath(); p.MoveTo(at + d * (rr + 1.5f)); p.LineTo(at + d * (rr + 3.5f)); p.Stroke();
                }
                p.fillColor = manual ? SunOn : SunOff;
                p.BeginPath(); p.Arc(at, rr, 0f, 360f); p.ClosePath(); p.Fill();
            }
            else
            {
                p.fillColor = MoonCol;
                p.BeginPath(); p.Arc(at, rr, 0f, 360f); p.ClosePath(); p.Fill();
                p.fillColor = manual ? Ink : Ink2;                       // «вигризка» — серп
                p.BeginPath(); p.Arc(at + new Vector2(2.6f, -1.6f), rr * 0.85f, 0f, 360f); p.ClosePath(); p.Fill();
            }
            p.strokeColor = manual ? Ink : Ink2;
            p.lineWidth = 1f;
            p.BeginPath(); p.Arc(at, rr, 0f, 360f); p.ClosePath(); p.Stroke();
        }
    }
}
