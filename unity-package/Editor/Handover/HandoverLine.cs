using AgenLink.Chat;
using UnityEngine.UIElements;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Handover
{
    /// <summary>
    /// The line above the message box: what the AI will be told and who gets it, with "See it" and a way to leave it out. It is
    /// drawn from <see cref="ChatRecord"/> only when that says so, never on a timer.
    /// </summary>
    internal sealed class HandoverLine : VisualElement
    {
        private readonly ChatModel _model;
        private readonly ChatRecord _record;
        internal readonly Label Line;
        internal readonly Button SeeButton, LeaveButton, TellButton, AgainButton;
        internal readonly VisualElement Details;
        private bool _open;

        public HandoverLine(ChatModel model, ChatRecord record)
        {
            _model = model;
            _record = record;
            AddToClassList("handover-dock");
            var body = Box("handover");
            body.Add(Box("handover-line",
                Line = Text("", "hint wrap handover-text"),
                SeeButton = Button(null, HandoverSays.SeeIt, "link", () => { _open = !_open; Draw(); }),
                LeaveButton = Button(null, "", "link", _record.LeaveOut),
                TellButton = Button(null, HandoverSays.TellAfterAll, "link", _record.TellAfterAll),
                AgainButton = Button(null, HandoverSays.TryAgain, "link", _record.TryAgain)));
            body.Add(Details = Box("handover-more"));
            Add(body);
            Draw();
        }

        /// <summary>Shows what the record says now. Hidden when there is nothing to say.</summary>
        public void Draw()
        {
            HandoverMessage waiting = _record.Message, left = _record.Left;
            string ai = _model.Ai;
            bool failed = _record.Failed && waiting.Waiting, shown = waiting.Waiting && !failed, talking = _model.Phase == "ready" || _model.Busy;
            Show(this, talking && (waiting.Waiting || left.Waiting));
            if (!waiting.Waiting && !left.Waiting) { _open = false; return; }

            bool running = false;
            foreach (ChatItem i in _model.Items) if (i.Kind == "user") { running = true; break; }
            Line.text = failed ? HandoverSays.Failed(ai) : shown ? HandoverSays.Waiting(ai, HandoverHost.CompanyOf(_model.CliId), waiting.From, waiting.SameAi) : HandoverSays.LeftOut(ai, left.From, left.SameAi);
            Show(SeeButton, shown);
            Show(LeaveButton, shown);
            Show(TellButton, !waiting.Waiting);
            Show(AgainButton, failed);
            LeaveButton.Q<Label>().text = HandoverSays.LeaveOut(running);
            SeeButton.Q<Label>().text = _open && shown ? HandoverSays.Hide : HandoverSays.SeeIt;
            Details.Clear();
            if (_open && shown) Details.Add(DetailsOf(ai, waiting.Text, false));
        }

        /// <summary>"See it", before and after sending: exactly what the AI gets, what is taken out, and "Delete the record".</summary>
        internal static VisualElement DetailsOf(string ai, string text, bool given)
        {
            VisualElement box = Box("handover-details", Text(HandoverSays.Details(ai, given), "hint wrap"));
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("card-code");
            scroll.Add(Selectable(text, "code-text"));
            box.Add(scroll);
            Button delete = null;
            bool sure = false;
            delete = Button(null, HandoverSays.Delete, "btn quiet", () =>
            {
                bool deleted = sure && HandoverHost.DeleteRecord();
                delete.SetEnabled(!deleted);
                delete.Q<Label>().text = deleted ? HandoverSays.Deleted : sure ? HandoverSays.NotDeleted : HandoverSays.DeleteSure;
                sure = true;   // the first click asks, the second one deletes
            });
            box.Add(Box("buttons", delete));
            return box;
        }

        private static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
    }
}
