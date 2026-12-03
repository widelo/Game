// A retro chat message in the lower left: a sender tag, then the text typed out letter by letter in PixelFont with
// a soft blip every other letter, a held beat once it is all there, then a fade. Full stops and commas pause the
// typing, so the dots of "..." land one at a time. Once typed, the last word glitches now and then.
//
// Drawn in OnGUI at GUI.depth -100: over the ordinary HUDs, under the run-over screen (-500) and the jumpscare
// (-1000). Hidden while the run is over. Typing runs on scaled time, so it pauses with the game.
using System.Collections.Generic;
using Game.Audio;
using UnityEngine;

namespace Game.Run
{
    [AddComponentMenu("")]
    public sealed class ChatPrompt : MonoBehaviour
    {
        public const int Columns = 30;
        public const int GuiDepth = -100;
        const float PopSeconds = 0.15f;
        const float StopPause = 0.28f, CommaPause = 0.12f;

        public float charsPerSecond = 26f;
        public float holdSeconds = 5f;
        public float fadeSeconds = 0.7f;
        [Range(0f, 1f)] public float blipVolume = 0.2f;

        static readonly Color Fill = new Color(0.02f, 0.035f, 0.025f, 0.88f);
        static readonly Color Border = new Color(0.35f, 0.9f, 0.45f);
        static readonly Color SenderColour = new Color(1f, 0.28f, 0.22f);
        static readonly Color TextColour = new Color(0.82f, 1f, 0.84f);
        static readonly Color GlitchColour = new Color(1f, 0.15f, 0.12f);
        const string GlitchChars = "#?/_-!0189";

        public bool IsShowing => _lines != null;
        public string Sender { get; private set; }
        public string Text { get; private set; }
        /// <summary>Characters typed so far (spaces between wrapped lines are not counted).</summary>
        public int Revealed { get; private set; }
        public int Total { get; private set; }
        public bool FullyTyped => IsShowing && Revealed >= Total;
        public IReadOnlyList<string> Lines => _lines;

        List<string> _lines;
        float _startAt, _typed, _pause, _doneAt;
        AudioSource _audio;
        readonly System.Random _rng = new System.Random(462);

        void Awake()
        {
            _audio = gameObject.AddComponent<AudioSource>();
            AudioDirector.Configure2D(_audio);
        }

        /// <summary>Pops up <paramref name="text"/> from <paramref name="sender"/> after <paramref name="delay"/> s,
        /// replacing any message on screen.</summary>
        public void Show(string sender, string text, float delay = 0f)
        {
            Sender = sender.ToUpperInvariant();
            Text = text;
            _lines = PixelFont.Wrap(text.ToUpperInvariant(), Columns);
            Total = 0;
            foreach (string line in _lines) Total += line.Length;
            Revealed = 0;
            _typed = 0f;
            _pause = 0f;
            _startAt = Time.time + Mathf.Max(0f, delay);
            _doneAt = float.PositiveInfinity;
        }

        public void Hide() { _lines = null; Revealed = 0; Total = 0; }

        void Update()
        {
            if (!IsShowing || Time.time < _startAt) return;
            if (Revealed >= Total)
            {
                if (Time.time - _doneAt > holdSeconds + fadeSeconds) Hide();
                return;
            }
            float dt = Time.deltaTime;
            if (_pause > 0f) { _pause -= dt; return; }

            _typed += charsPerSecond * dt;
            while (Revealed < Total && Revealed < Mathf.FloorToInt(_typed))
            {
                char c = CharAt(Revealed);
                Revealed++;
                if (c != ' ' && Revealed % 2 == 1) Blip();
                float pause = c == '.' || c == '!' || c == '?' ? StopPause : c == ',' ? CommaPause : 0f;
                if (pause > 0f && Revealed < Total) { _pause = pause; _typed = Revealed; break; }
            }
            if (Revealed >= Total) _doneAt = Time.time;
        }

        char CharAt(int index)
        {
            foreach (string line in _lines)
            {
                if (index < line.Length) return line[index];
                index -= line.Length;
            }
            return ' ';
        }

        void Blip()
        {
            if (_audio == null) return;
            AudioDirector director = AudioDirector.Instance;
            float bus = director != null ? director.BusVolume(AudioBus.Sfx) : 1f;
            _audio.pitch = 0.92f + 0.2f * (float)_rng.NextDouble();
            _audio.PlayOneShot(ProceduralClips.ChatBlip(), blipVolume * bus);
        }

        /// <summary>0..1: pops in over PopSeconds, holds, fades out after the hold.</summary>
        float Alpha()
        {
            float since = Time.time - _startAt;
            if (since < 0f) return 0f;
            float a = Mathf.Clamp01(since / PopSeconds);
            float after = Time.time - _doneAt - holdSeconds;
            if (after > 0f) a *= 1f - Mathf.Clamp01(after / fadeSeconds);
            return a;
        }

        void OnGUI()
        {
            GUI.depth = GuiDepth; // set on every call: the depth sort uses the value from earlier frames
            if (!IsShowing || Event.current.type != EventType.Repaint) return;
            RunDirector run = RunDirector.Instance;
            if (run != null && run.IsRunOver) return;
            float alpha = Alpha();
            if (alpha <= 0f) return;

            float px = Mathf.Max(2f, Mathf.Round(Screen.height / 260f));
            float pad = 4f * px;
            float lineH = (PixelFont.CellHeight + 1) * px;
            float w = PixelFont.Width(Columns, px) + 2f * pad;
            float h = pad + lineH + 3f * px + _lines.Count * lineH + pad;
            float x = Mathf.Round(Screen.width * 0.02f);
            float y = Mathf.Round(Screen.height - h - Screen.height * 0.06f + (1f - alpha) * 6f * px);

            Color old = GUI.color;
            Texture2D white = Texture2D.whiteTexture;
            // Panel with notched (pixel-rounded) corners.
            GUI.color = new Color(Fill.r, Fill.g, Fill.b, Fill.a * alpha);
            GUI.DrawTexture(new Rect(x + px, y + px, w - 2f * px, h - 2f * px), white);
            GUI.color = new Color(Border.r, Border.g, Border.b, alpha);
            GUI.DrawTexture(new Rect(x + px, y, w - 2f * px, px), white);
            GUI.DrawTexture(new Rect(x + px, y + h - px, w - 2f * px, px), white);
            GUI.DrawTexture(new Rect(x, y + px, px, h - 2f * px), white);
            GUI.DrawTexture(new Rect(x + w - px, y + px, px, h - 2f * px), white);

            float tx = x + pad, ty = y + pad;
            GUI.color = new Color(SenderColour.r, SenderColour.g, SenderColour.b, alpha);
            PixelFont.Draw(Sender + ":", tx, ty, px);
            GUI.color = new Color(Border.r, Border.g, Border.b, 0.35f * alpha);
            GUI.DrawTexture(new Rect(tx, ty + lineH, w - 2f * pad, px), white);
            ty += lineH + 3f * px;

            // Body, typed so far, with a blinking caret after the last letter.
            int left = Revealed;
            bool caretOn = Mathf.Repeat(Time.unscaledTime, 0.8f) < 0.45f;
            bool glitch = FullyTyped && _rng.NextDouble() < 0.06;
            for (int i = 0; i < _lines.Count && left >= 0; i++)
            {
                string line = _lines[i];
                int shown = Mathf.Min(left, line.Length);
                if (glitch && i == _lines.Count - 1) line = Glitched(line);
                GUI.color = new Color(TextColour.r, TextColour.g, TextColour.b, alpha);
                if (glitch && i == _lines.Count - 1) GUI.color = new Color(GlitchColour.r, GlitchColour.g, GlitchColour.b, alpha);
                PixelFont.Draw(line, tx, ty, px, shown);
                bool caretHere = shown < line.Length || i == _lines.Count - 1;
                if (caretHere && caretOn)
                {
                    GUI.color = new Color(TextColour.r, TextColour.g, TextColour.b, alpha);
                    PixelFont.Draw("_", tx + PixelFont.Width(shown, px), ty, px);
                }
                if (caretHere) break;
                left -= line.Length;
                ty += lineH;
            }
            GUI.color = old;
        }

        /// <summary><paramref name="line"/> with one letter of its last word swapped for noise.</summary>
        string Glitched(string line)
        {
            int start = line.LastIndexOf(' ') + 1;
            int len = line.Length - start;
            if (len <= 0) return line;
            char[] chars = line.ToCharArray();
            int at = start + _rng.Next(len);
            chars[at] = GlitchChars[_rng.Next(GlitchChars.Length)];
            return new string(chars);
        }
    }
}
