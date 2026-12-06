using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ArabicDictation
{
    // ------------------------------------------------------------------ Arabic question dialog
    // Windows' own message box shows "Yes"/"No" in the Windows language (often English).
    // Returns the index of the clicked button, or -1 if closed.
    static class Dialogs
    {
        public static int Ask(Form owner, string title, string question, params string[] buttons)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.TopMost = true;
                f.RightToLeft = RightToLeft.Yes;
                f.RightToLeftLayout = true;
                f.Font = new Font("Tahoma", 13f);
                f.AutoSize = true;
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                f.Padding = new Padding(18);

                TableLayoutPanel t = new TableLayoutPanel();
                t.AutoSize = true;
                t.ColumnCount = 1;
                Label l = new Label();
                l.Text = question;
                l.AutoSize = true;
                l.MaximumSize = new Size(460, 0);
                l.Margin = new Padding(0, 0, 0, 16);
                t.Controls.Add(l);

                FlowLayoutPanel row = new FlowLayoutPanel();
                row.AutoSize = true;
                row.FlowDirection = FlowDirection.LeftToRight;   // mirrored by RightToLeftLayout: first button on the right
                row.WrapContents = false;
                int choice = -1;
                for (int i = 0; i < buttons.Length; i++)
                {
                    Button b = new Button();
                    b.Text = buttons[i];
                    b.AutoSize = true;
                    b.MinimumSize = new Size(110, 44);
                    b.Margin = new Padding(6, 0, 6, 0);
                    int idx = i;
                    b.Click += delegate { choice = idx; f.Close(); };
                    row.Controls.Add(b);
                    if (i == 0) f.AcceptButton = b;
                    if (i == buttons.Length - 1) f.CancelButton = b;
                }
                t.Controls.Add(row);
                f.Controls.Add(t);
                if (owner != null && owner.Visible) f.ShowDialog(owner); else f.ShowDialog();
                return choice;
            }
        }
    }
}
