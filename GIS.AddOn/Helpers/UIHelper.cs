using System;
using SAPbouiCOM;
using GIS.Framework.Helpers;

namespace GIS.AddOn.Helpers
{
    public static class UIHelper
    {
        public static void DrawLegacyButtonCombos(Form oForm)
        {
            try
            {
                oForm.Freeze(true);

                bool isOWTR = (oForm.TypeEx == "940");

                // 1. Create btnEInv (Skip for OWTR)
                Item oItemEInv = null;
                ButtonCombo oComboEInv = null;
                if (!isOWTR)
                {
                    try
                    {
                        oItemEInv = oForm.Items.Item("btnEInv");
                        oComboEInv = (ButtonCombo)oItemEInv.Specific;
                    }
                    catch
                    {
                        oItemEInv = oForm.Items.Add("btnEInv", BoFormItemTypes.it_BUTTON_COMBO);
                        // Determine base button ID based on form type
                        string baseBtnId = "2"; // fallback
                        try { if (oForm.Items.Item("10000330") != null) baseBtnId = "10000330"; } catch { }

                        oItemEInv.Left = oForm.Items.Item(baseBtnId).Left - 110;
                        oItemEInv.Top = oForm.Items.Item(baseBtnId).Top;
                        oItemEInv.Width = oForm.Items.Item(baseBtnId).Width;
                        oItemEInv.Height = oForm.Items.Item(baseBtnId).Height;
                        oItemEInv.LinkTo = baseBtnId;

                        oComboEInv = (ButtonCombo)oItemEInv.Specific;
                        oComboEInv.ValidValues.Add("E-Invoice", "E-Invoice");
                        oComboEInv.ValidValues.Add("Generate", "Generate E-Invoice");
                        oComboEInv.ValidValues.Add("Cancel", "Cancel E-Invoice");
                        oItemEInv.DisplayDesc = true;
                    }
                    oComboEInv.Caption = "E-Invoice";
                    // Grey out (disable) E-Invoice button in JEGIS while keeping all code intact
                    oItemEInv.Enabled = false;
                    oItemEInv.SetAutoManagedAttribute(BoAutoManagedAttr.ama_Editable, -1, BoModeVisualBehavior.mvb_False);
                }

                // 2. Create btnEWay
                Item oItemEWay;
                ButtonCombo oComboEWay;
                try
                {
                    oItemEWay = oForm.Items.Item("btnEWay");
                    oComboEWay = (ButtonCombo)oItemEWay.Specific;
                }
                catch
                {
                    oItemEWay = oForm.Items.Add("btnEWay", BoFormItemTypes.it_BUTTON_COMBO);
                    
                    if (isOWTR)
                    {
                        // Anchor directly to base button for OWTR
                        string baseBtnId = "2"; // fallback
                        try { if (oForm.Items.Item("1250000074") != null) baseBtnId = "1250000074"; } catch { }
                        
                        oItemEWay.Left = oForm.Items.Item(baseBtnId).Left - 110;
                        oItemEWay.Top = oForm.Items.Item(baseBtnId).Top;
                        oItemEWay.Width = oForm.Items.Item(baseBtnId).Width;
                        oItemEWay.Height = oForm.Items.Item(baseBtnId).Height;
                        oItemEWay.LinkTo = baseBtnId;
                    }
                    else
                    {
                        // Anchor to btnEInv for standard documents
                        oItemEWay.Left = oItemEInv.Left - 110;
                        oItemEWay.Top = oItemEInv.Top;
                        oItemEWay.Width = oItemEInv.Width;
                        oItemEWay.Height = oItemEInv.Height;
                        oItemEWay.LinkTo = "btnEInv";
                    }

                    oComboEWay = (ButtonCombo)oItemEWay.Specific;
                    oComboEWay.ValidValues.Add("EWayBill", "E-WayBill");
                    oComboEWay.ValidValues.Add("Generate", "Generate E-WayBill");
                    oComboEWay.ValidValues.Add("Cancel", "Cancel E-WayBill");
                    oComboEWay.ValidValues.Add("Inv Transfer", "Inventory Transfer");
                    oComboEWay.ValidValues.Add("UpdateVehicle", "Update Part B");
                    oComboEWay.ValidValues.Add("ExtendValidity", "Extend Validity");
                    oComboEWay.ValidValues.Add("UpdateTrans", "Update Transporter");
                    oItemEWay.DisplayDesc = true;
                }
                oComboEWay.Caption = "E-WayBill";

                // 3. Create btnComb (Skip for OWTR)
                Item oItemComb = null;
                ButtonCombo oComboComb = null;
                if (!isOWTR)
                {
                    try
                    {
                        oItemComb = oForm.Items.Item("btnComb");
                        oComboComb = (ButtonCombo)oItemComb.Specific;
                    }
                    catch
                    {
                        oItemComb = oForm.Items.Add("btnComb", BoFormItemTypes.it_BUTTON_COMBO);
                        oItemComb.Left = oItemEWay.Left - 110;
                        oItemComb.Top = oItemEWay.Top;
                        oItemComb.Width = oItemEWay.Width;
                        oItemComb.Height = oItemEWay.Height;
                        oItemComb.LinkTo = "btnEWay";

                        oComboComb = (ButtonCombo)oItemComb.Specific;
                        oComboComb.ValidValues.Add("Combined", "Combined");
                        oComboComb.ValidValues.Add("Generate", "Generate Combined");
                        oItemComb.DisplayDesc = true;
                    }
                    oComboComb.Caption = "Combined";
                    // Grey out (disable) Combined button in JEGIS while keeping all code intact
                    oItemComb.Enabled = false;
                    oItemComb.SetAutoManagedAttribute(BoAutoManagedAttr.ama_Editable, -1, BoModeVisualBehavior.mvb_False);
                }

                oForm.Freeze(false);
            }
            catch (Exception ex)
            {
                if (oForm != null) oForm.Freeze(false);
                LoggerHelper.Log($"Error drawing UI: {ex.Message}");
            }
        }

        public static void DrawBpGstVerifyButton(Form oForm)
        {
            try
            {
                oForm.Freeze(true);

                // Avoid duplicate creation
                try
                {
                    if (oForm.Items.Item("btnVerGst") != null)
                    {
                        oForm.Freeze(false);
                        return;
                    }
                }
                catch { }

                Item oBtnItem = oForm.Items.Add("btnVerGst", BoFormItemTypes.it_BUTTON);
                Button oBtn = (Button)oBtnItem.Specific;
                oBtn.Caption = "Verify GST";

                bool positioned = false;

                // Strategy 1: If a standalone EditText bound to CRD1.GSTRegnNo exists, place directly next to it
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
                                    oBtnItem.Left = itm.Left + itm.Width + 5;
                                    oBtnItem.Top = itm.Top;
                                    oBtnItem.Width = 78;
                                    oBtnItem.Height = Math.Max(itm.Height, 19);
                                    oBtnItem.FromPane = itm.FromPane;
                                    oBtnItem.ToPane = itm.ToPane;
                                    oBtnItem.LinkTo = itm.UniqueID;
                                    positioned = true;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                // Strategy 2: Standard SAP B1 India Localization - Addresses tab (Pane 7), Matrix 178
                if (!positioned)
                {
                    try
                    {
                        Item mtxItem = oForm.Items.Item("178");
                        oBtnItem.FromPane = mtxItem.FromPane > 0 ? mtxItem.FromPane : 7;
                        oBtnItem.ToPane = mtxItem.ToPane > 0 ? mtxItem.ToPane : 7;
                        oBtnItem.Width = 80;
                        oBtnItem.Height = 19;

                        if (mtxItem.Left + mtxItem.Width + 90 <= oForm.ClientWidth)
                        {
                            oBtnItem.Left = mtxItem.Left + mtxItem.Width + 6;
                            oBtnItem.Top = mtxItem.Top + Math.Max(0, mtxItem.Height - 40);
                        }
                        else
                        {
                            oBtnItem.Left = mtxItem.Left + Math.Max(0, mtxItem.Width - 82);
                            oBtnItem.Top = mtxItem.Top + mtxItem.Height + 3;
                        }
                        oBtnItem.LinkTo = "178";
                        positioned = true;
                    }
                    catch { }
                }

                // Strategy 3: Fallback next to Cancel button (Item 2) on all panes
                if (!positioned)
                {
                    Item cancelItem = oForm.Items.Item("2");
                    oBtnItem.Left = cancelItem.Left + cancelItem.Width + 8;
                    oBtnItem.Top = cancelItem.Top;
                    oBtnItem.Width = 80;
                    oBtnItem.Height = cancelItem.Height;
                    oBtnItem.FromPane = 0;
                    oBtnItem.ToPane = 0;
                    oBtnItem.LinkTo = "2";
                }

                // Keep Verify GST clickable in Add, Update, OK, and Find modes
                oBtnItem.SetAutoManagedAttribute(BoAutoManagedAttr.ama_Editable, -1, BoModeVisualBehavior.mvb_True);
                oForm.Freeze(false);
                LoggerHelper.Log("Successfully added 'Verify GST' button to BP Master (Form 134).");
            }
            catch (Exception ex)
            {
                try { if (oForm != null) oForm.Freeze(false); } catch { }
                LoggerHelper.Log($"Error drawing BP Verify GST button: {ex.Message}");
            }
        }
    }
}
