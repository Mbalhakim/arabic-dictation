using System.Drawing;
using System.Windows.Forms;

namespace ArabicDictation
{
    // Look shared by both windows: dark background, large bold labels used as buttons (simpler and
    // bigger targets than standard buttons for older users).
    static class Ui
    {
        public static readonly Color Green = Color.FromArgb(34, 139, 58);
        public static readonly Color Red = Color.FromArgb(196, 36, 36);
        public static readonly Color Orange = Color.FromArgb(214, 122, 0);
        public static readonly Color Back = Color.FromArgb(40, 40, 44);
        public static readonly Color Bar = Color.FromArgb(24, 24, 27);
        public static readonly Color Hint = Color.FromArgb(190, 190, 190);
        public static readonly Color GrayButton = Color.FromArgb(70, 70, 75);
        public static readonly Color GoodText = Color.FromArgb(150, 230, 150);
        public static readonly Color WarnText = Color.FromArgb(255, 210, 120);
        public static readonly Color ErrorText = Color.FromArgb(255, 150, 140);

        public static Label MakeButton(string text, float size, Color back)
        {
            Label b = new Label();
            b.Text = text;
            b.ForeColor = Color.White;
            b.BackColor = back;
            b.Font = new Font("Segoe UI", size, FontStyle.Bold);
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.Cursor = Cursors.Hand;
            return b;
        }
    }
}
