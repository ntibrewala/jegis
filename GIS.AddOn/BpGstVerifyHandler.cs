using System;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GIS.Framework;
using GIS.Framework.Helpers;
using SAPbouiCOM;

namespace GIS.AddOn
{
    internal static class BpGstVerifyHandler
    {
        private static readonly Regex GstinFindRegex = new Regex(
            @"[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z]{1}[1-9A-Z]{1}Z[0-9A-Z]{1}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static void HandleVerifyClick(SAPbouiCOM.Application oApplication, SAPbobsCOM.Company oCompany, SAPbouiCOM.Form oForm)
        {
            try
            {
                // 1. Read GSTIN and DB credentials/URLs on SAP main thread (fast, <20ms, zero cross-thread COM issues)
                string detectedGstin = ExtractGstinFromBpForm(oForm);
                var dbHelper = new DatabaseHelper(oCompany);
                GstinVerifyContext ctx = GstinVerifyEngine.PrepareContextOnMainThread(dbHelper, detectedGstin);

                // 2. Launch non-blocking STA dialog (NEVER call t.Join() on SAP's UI Event thread!)
                Thread uiThread = new Thread(() =>
                {
                    try
                    {
                        ShowUnifiedVerifyDialog(ctx, detectedGstin);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.LogError("BpGstVerifyHandler.ShowUnifiedVerifyDialog", ex);
                        MessageBox.Show("Verify GST Error: " + ex.Message, "Verify GST", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                });
                uiThread.IsBackground = true;
                uiThread.SetApartmentState(ApartmentState.STA);
                uiThread.Start();
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("BpGstVerifyHandler.HandleVerifyClick", ex);
                oApplication?.StatusBar?.SetText($"Verify GST Error: {ex.Message}", BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
            }
        }

        private static string ExtractGstinFromBpForm(SAPbouiCOM.Form oForm)
        {
            // Method 1: Standalone EditText bound to CRD1.GSTRegnNo
            try
            {
                for (int i = 0; i < oForm.Items.Count; i++)
                {
                    Item itm = oForm.Items.Item(i);
                    if (itm.Type == BoFormItemTypes.it_EDIT)
                    {
                        try
                        {
                            EditText et = (EditText)itm.Specific;
                            if (et.DataBind != null && et.DataBind.DataBound &&
                                string.Equals(et.DataBind.TableName, "CRD1", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(et.DataBind.Alias, "GSTRegnNo", StringComparison.OrdinalIgnoreCase))
                            {
                                string val = (et.Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(val)) return val;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Method 2: Addresses Matrix 178
            try
            {
                Matrix oMtx178 = (Matrix)oForm.Items.Item("178").Specific;

                for (int c = 0; c < oMtx178.Columns.Count; c++)
                {
                    try
                    {
                        Column col = oMtx178.Columns.Item(c);
                        if (col.DataBind != null && col.DataBind.DataBound &&
                            string.Equals(col.DataBind.Alias, "GSTRegnNo", StringComparison.OrdinalIgnoreCase))
                        {
                            int selRow = oMtx178.GetNextSelectedRow(0, BoOrderType.ot_RowOrder);
                            if (selRow > 0 && selRow <= oMtx178.VisualRowCount)
                            {
                                string v = (((EditText)col.Cells.Item(selRow).Specific).Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(v)) return v;
                            }
                            for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                            {
                                string v = (((EditText)col.Cells.Item(r).Specific).Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(v)) return v;
                            }
                        }
                    }
                    catch { }
                }

                if (oMtx178.Columns.Count >= 2)
                {
                    for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                    {
                        try
                        {
                            string lbl = (((EditText)oMtx178.Columns.Item(0).Cells.Item(r).Specific).Value ?? "").Trim();
                            string val = (((EditText)oMtx178.Columns.Item(1).Cells.Item(r).Specific).Value ?? "").Trim();

                            if (!string.IsNullOrEmpty(lbl) &&
                                (lbl.IndexOf("GSTIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 lbl.IndexOf("GST Reg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 lbl.IndexOf("GST No", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                if (!string.IsNullOrEmpty(val)) return val;
                            }
                        }
                        catch { }
                    }

                    for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                    {
                        try
                        {
                            string val = (((EditText)oMtx178.Columns.Item(1).Cells.Item(r).Specific).Value ?? "").Trim();
                            if (val.Length == 15 && GstinFindRegex.IsMatch(val)) return val;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Method 3: CRD1 DBDataSource
            try
            {
                DBDataSource crd1 = oForm.DataSources.DBDataSources.Item("CRD1");
                if (crd1 != null && crd1.Size > 0)
                {
                    int offset = crd1.Offset;
                    if (offset >= 0 && offset < crd1.Size)
                    {
                        string activeVal = (crd1.GetValue("GSTRegnNo", offset) ?? "").Trim();
                        if (!string.IsNullOrEmpty(activeVal)) return activeVal;
                    }
                    for (int i = 0; i < crd1.Size; i++)
                    {
                        string v = (crd1.GetValue("GSTRegnNo", i) ?? "").Trim();
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
            }
            catch { }

            return "";
        }

        private static void ShowUnifiedVerifyDialog(GstinVerifyContext ctx, string initialGstin)
        {
            using (System.Windows.Forms.Form dlg = new System.Windows.Forms.Form())
            {
                dlg.Text = "Verify GST — CharteredInfo GST Portal";
                dlg.Width = 640;
                dlg.Height = 645;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterScreen;
                dlg.ShowInTaskbar = true;
                dlg.Shown += (s, e) =>
                {
                    dlg.TopMost = true;
                    dlg.Activate();
                    dlg.BringToFront();
                    dlg.TopMost = false;
                };
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Color.White;

                // Top input bar
                Label lblInput = new Label
                {
                    Left = 18,
                    Top = 16,
                    Width = 60,
                    Height = 22,
                    Text = "GSTIN:",
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };

                TextBox txtGstin = new TextBox
                {
                    Left = 82,
                    Top = 13,
                    Width = 270,
                    Height = 28,
                    MaxLength = 15,
                    CharacterCasing = CharacterCasing.Upper,
                    Font = new Font("Consolas", 12f, FontStyle.Bold),
                    Text = (initialGstin ?? "").Trim().ToUpperInvariant()
                };

                System.Windows.Forms.Button btnVerify = new System.Windows.Forms.Button
                {
                    Text = "Verify GST",
                    Left = 365,
                    Top = 12,
                    Width = 115,
                    Height = 30,
                    BackColor = Color.FromArgb(0, 102, 204),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };

                System.Windows.Forms.Button btnCopy = new System.Windows.Forms.Button
                {
                    Text = "Copy Details",
                    Left = 490,
                    Top = 12,
                    Width = 112,
                    Height = 30,
                    Enabled = false,
                    Font = new Font("Segoe UI", 9f)
                };

                // Status banner
                Panel banner = new Panel
                {
                    Left = 18,
                    Top = 52,
                    Width = 584,
                    Height = 40,
                    BackColor = Color.FromArgb(240, 244, 248)
                };
                Label lblBanner = new Label
                {
                    Left = 12,
                    Top = 10,
                    Width = 560,
                    Height = 22,
                    Text = "Click 'Verify GST' to fetch live details from CharteredInfo GST Portal.",
                    ForeColor = Color.FromArgb(55, 71, 79),
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };
                banner.Controls.Add(lblBanner);

                // Duplicate SAP BP strip
                Label lblDup = new Label
                {
                    Left = 18,
                    Top = 98,
                    Width = 584,
                    Height = 22,
                    Text = string.IsNullOrWhiteSpace(ctx.ExistingSapBpSummary)
                        ? ""
                        : $"Existing SAP BP with this GSTIN: {ctx.ExistingSapBpSummary}",
                    ForeColor = Color.FromArgb(230, 81, 0),
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
                };

                dlg.Controls.Add(lblInput);
                dlg.Controls.Add(txtGstin);
                dlg.Controls.Add(btnVerify);
                dlg.Controls.Add(btnCopy);
                dlg.Controls.Add(banner);
                dlg.Controls.Add(lblDup);

                int y = 124;
                Func<string, bool, TextBox> addRow = (label, isBold) =>
                {
                    Label lbl = new Label
                    {
                        Left = 18,
                        Top = y + 3,
                        Width = 155,
                        Height = 20,
                        Text = label,
                        ForeColor = Color.FromArgb(80, 80, 80),
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                    };
                    TextBox tb = new TextBox
                    {
                        Left = 178,
                        Top = y,
                        Width = 424,
                        Height = 22,
                        ReadOnly = true,
                        BackColor = Color.FromArgb(248, 249, 250),
                        BorderStyle = BorderStyle.FixedSingle,
                        Text = "",
                        Font = new Font("Segoe UI", 9.5f, isBold ? FontStyle.Bold : FontStyle.Regular)
                    };
                    dlg.Controls.Add(lbl);
                    dlg.Controls.Add(tb);
                    y += 28;
                    return tb;
                };

                TextBox tbGstin = addRow("GSTIN:", true);
                TextBox tbPan = addRow("PAN:", false);
                TextBox tbLegal = addRow("Legal Name:", true);
                TextBox tbTrade = addRow("Trade Name:", true);
                TextBox tbStatus = addRow("GST Status:", true);
                TextBox tbTxp = addRow("Taxpayer Type:", false);
                TextBox tbBlk = addRow("E-Way Bill Status:", false);
                TextBox tbReg = addRow("Registration Date:", false);
                TextBox tbDreg = addRow("Cancellation Date:", false);
                TextBox tbState = addRow("State:", false);
                TextBox tbDoor = addRow("Door / Bldg / Floor:", false);
                TextBox tbStreet = addRow("Street:", false);
                TextBox tbLoc = addRow("Locality / City:", false);
                TextBox tbPin = addRow("Pincode:", false);

                Label lblAddr = new Label
                {
                    Left = 18,
                    Top = y + 3,
                    Width = 155,
                    Height = 20,
                    Text = "Full Address:",
                    ForeColor = Color.FromArgb(80, 80, 80),
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                };
                TextBox tbFullAddr = new TextBox
                {
                    Left = 178,
                    Top = y,
                    Width = 424,
                    Height = 48,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    BackColor = Color.FromArgb(248, 249, 250),
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = new Font("Segoe UI", 9f)
                };
                dlg.Controls.Add(lblAddr);
                dlg.Controls.Add(tbFullAddr);
                y += 56;

                System.Windows.Forms.Button btnClose = new System.Windows.Forms.Button
                {
                    Text = "Close",
                    Left = 507,
                    Top = y,
                    Width = 95,
                    Height = 30,
                    DialogResult = DialogResult.Cancel,
                    Font = new Font("Segoe UI", 9f)
                };
                dlg.Controls.Add(btnClose);
                dlg.AcceptButton = btnVerify;
                dlg.CancelButton = btnClose;

                GstinDetailsResult lastResult = null;
                string lastStateDisplay = "";

                btnCopy.Click += (s, e) =>
                {
                    if (lastResult != null)
                    {
                        try
                        {
                            Clipboard.SetText(BuildCopyText(lastResult, lastStateDisplay));
                            btnCopy.Text = "Copied!";
                        }
                        catch { }
                    }
                };

                btnVerify.Click += async (s, e) =>
                {
                    string input = (txtGstin.Text ?? "").Trim().ToUpperInvariant();
                    btnVerify.Enabled = false;
                    btnVerify.Text = "Verifying...";
                    btnCopy.Enabled = false;
                    btnCopy.Text = "Copy Details";
                    banner.BackColor = Color.FromArgb(255, 248, 225);
                    lblBanner.ForeColor = Color.FromArgb(141, 110, 99);
                    lblBanner.Text = $"Contacting CharteredInfo GST Portal for {input}...";

                    GstinDetailsResult res = await Task.Run(() => GstinVerifyEngine.VerifyGstinUsingContext(ctx, input));

                    btnVerify.Enabled = true;
                    btnVerify.Text = "Verify GST";

                    if (res == null || !res.Success)
                    {
                        banner.BackColor = Color.FromArgb(255, 235, 238);
                        lblBanner.ForeColor = Color.FromArgb(183, 28, 28);
                        lblBanner.Text = "Error: " + (res?.ErrorMessage ?? "Unknown error.");
                        return;
                    }

                    lastResult = res;
                    bool isActive = string.Equals(res.Status, "ACT", StringComparison.OrdinalIgnoreCase);
                    bool isBlocked = string.Equals(res.BlockStatus, "B", StringComparison.OrdinalIgnoreCase);

                    banner.BackColor = isActive && !isBlocked ? Color.FromArgb(232, 245, 233) : Color.FromArgb(255, 235, 238);
                    lblBanner.ForeColor = isActive && !isBlocked ? Color.FromArgb(27, 94, 32) : Color.FromArgb(183, 28, 28);
                    lblBanner.Text = (isActive ? $"GSTIN VERIFIED — {res.StatusDesc}" : $"WARNING — {res.StatusDesc.ToUpperInvariant()}")
                        + (isBlocked ? "  |  E-WAY BILL BLOCKED" : "");

                    lastStateDisplay = string.IsNullOrWhiteSpace(res.StateName)
                        ? res.StateCode
                        : $"{res.StateCode} - {res.StateName} ({res.SapStateCode})";

                    tbGstin.Text = ValOrDash(res.Gstin);
                    tbPan.Text = ValOrDash(res.Pan);
                    tbLegal.Text = ValOrDash(res.LegalName);
                    tbTrade.Text = ValOrDash(res.TradeName);
                    tbStatus.Text = ValOrDash(res.StatusDesc);
                    tbTxp.Text = ValOrDash(res.TaxpayerTypeDesc);
                    tbBlk.Text = ValOrDash(res.BlockStatusDesc);
                    tbReg.Text = ValOrDash(res.RegistrationDate);
                    tbDreg.Text = ValOrDash(res.DeregistrationDate);
                    tbState.Text = ValOrDash(lastStateDisplay);
                    tbDoor.Text = ValOrDash(JoinNonEmpty(", ", res.AddrBno, res.AddrFlno, res.AddrBnm));
                    tbStreet.Text = ValOrDash(res.AddrSt);
                    tbLoc.Text = ValOrDash(res.AddrLoc);
                    tbPin.Text = ValOrDash(res.Pincode);
                    tbFullAddr.Text = ValOrDash(res.FullAddress);
                    btnCopy.Enabled = true;
                };

                dlg.ShowDialog();
            }
        }

        private static string ValOrDash(string s) => string.IsNullOrWhiteSpace(s) ? "-" : s;

        private static string JoinNonEmpty(string sep, params string[] parts)
        {
            var sb = new StringBuilder();
            foreach (var p in parts)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    if (sb.Length > 0) sb.Append(sep);
                    sb.Append(p.Trim());
                }
            }
            return sb.ToString();
        }

        private static string BuildCopyText(GstinDetailsResult info, string stateDisplay)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"GSTIN: {info.Gstin}");
            sb.AppendLine($"PAN: {info.Pan}");
            sb.AppendLine($"Status: {info.StatusDesc}");
            sb.AppendLine($"Legal Name: {info.LegalName}");
            sb.AppendLine($"Trade Name: {info.TradeName}");
            sb.AppendLine($"Taxpayer Type: {info.TaxpayerTypeDesc}");
            sb.AppendLine($"E-Way Bill Status: {info.BlockStatusDesc}");
            sb.AppendLine($"Registration Date: {info.RegistrationDate}");
            if (!string.IsNullOrWhiteSpace(info.DeregistrationDate))
                sb.AppendLine($"Cancellation Date: {info.DeregistrationDate}");
            sb.AppendLine($"State: {stateDisplay}");
            sb.AppendLine($"Address: {info.FullAddress}");
            if (!string.IsNullOrWhiteSpace(info.ExistingSapBpSummary))
                sb.AppendLine($"Existing SAP BP: {info.ExistingSapBpSummary}");
            return sb.ToString();
        }
    }
}
