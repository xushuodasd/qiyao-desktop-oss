using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qiyao
{
    internal static class AccountDevices
    {
        internal static async Task ShowAsync(Form owner, DesktopAccount account)
        {
            var response = (IDictionary<string, object>)await account.DevicesAsync();
            var session = account.Current;
            if (owner.IsDisposed || session == null) return;
            using (var dialog = new Form {
                Text = "已登录设备", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(560, 300),
                MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog
            })
            {
                var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "已登录设备" };
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
                var close = new Button { Text = "关闭", DialogResult = DialogResult.Cancel, AutoSize = true };
                var revoke = new Button { Text = "撤销所选设备", Enabled = false, AutoSize = true };
                var feedback = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10), Text = "当前设备可通过「退出账号」撤销。" };
                foreach (var raw in (IEnumerable)response["items"])
                {
                    var value = raw as IDictionary<string, object>;
                    if (value == null) continue;
                    Guid id;
                    if (!Guid.TryParse(DesktopAccount.Field(value, "id"), out id)) continue;
                    list.Items.Add(new Item {
                        Id = id, Current = id.ToString("D") == session.DeviceId,
                        Label = DesktopAccount.Field(value, "label"), LastSeen = DesktopAccount.Field(value, "lastSeenAt")
                    });
                }
                list.SelectedIndexChanged += delegate {
                    var item = list.SelectedItem as Item;
                    revoke.Enabled = item != null && !item.Current;
                };
                revoke.Click += async delegate {
                    var item = list.SelectedItem as Item;
                    if (item == null || item.Current) return;
                    if (!WorkspaceDialog.Present(dialog, "撤销设备", "该设备需要重新登录才能访问平台。", "撤销设备", true)) return;
                    revoke.Enabled = false;
                    try
                    {
                        await account.RevokeDeviceAsync(item.Id);
                        if (!dialog.IsDisposed) list.Items.Remove(item);
                    }
                    catch (Exception error)
                    {
                        if (!dialog.IsDisposed) { feedback.Text = error.Message; revoke.Enabled = true; }
                    }
                };
                footer.Controls.Add(close);
                footer.Controls.Add(revoke);
                dialog.Controls.Add(list);
                dialog.Controls.Add(feedback);
                dialog.Controls.Add(footer);
                dialog.CancelButton = close;
                dialog.ShowDialog(owner);
            }
        }

        private sealed class Item
        {
            internal Guid Id;
            internal bool Current;
            internal string Label, LastSeen;

            public override string ToString()
            {
                DateTimeOffset when;
                string time = DateTimeOffset.TryParse(LastSeen, out when) ? when.LocalDateTime.ToString("g") : "";
                return Label + (Current ? "（当前设备）" : "") + "  " + time;
            }
        }
    }
}
