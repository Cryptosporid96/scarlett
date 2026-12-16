using Microsoft.Win32;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// A Lenovo Legion Go model, recognized from the firmware. Setup names it, and marks its support experimental
    /// while it hasn't been confirmed on a device (<see cref="LegionModel.IsExperimental"/>): the original Legion Go and
    /// the Legion Go S. The Legion Go 2 is fully supported.
    /// </summary>
    internal sealed record LegionHandheld(string Id, string Name, bool IsExperimental, params string[] FirmwareIds)
    {
        // The Legion Go models come from LegionModel, which also drives their power control and extra buttons.
        private static readonly LegionHandheld[] Legion =
            LegionModel.Models.Select(model => new LegionHandheld(model.Id, model.Name, model.IsExperimental, model.ProductIds)).ToArray();

        /// <summary>Every model, for a list to pick from.</summary>
        internal static IReadOnlyList<LegionHandheld> All => Legion;

        private static readonly Lazy<LegionHandheld?> Detected = new(Detect);
        internal static LegionHandheld? Current => Detected.Value;

        internal static LegionHandheld? Match(string maker, string boardMaker, string product, string bios = "") =>
            LegionModel.Match(maker, boardMaker, product, bios) is { } legion ? Array.Find(Legion, model => model.Id == legion.Id) : null;

        private static LegionHandheld? Detect()
        {
            try
            {
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string Read(string field) => bios?.GetValue(field) as string ?? "";
                string maker = Read("SystemManufacturer"), product = Read("SystemProductName");
                string boardMaker = Read("BaseBoardManufacturer"), board = Read("BaseBoardProduct");
                if (LegionModel.PreviewProduct is { } preview) (maker, boardMaker, product) = ("LENOVO", "LENOVO", preview);
                var model = Match(maker, boardMaker, product, Read("BIOSVersion"));
                DebugLogger.Log($"[Device] Legion match: {model?.Name ?? "none"}; manufacturer '{maker}', product '{product}', "
                    + $"board manufacturer '{boardMaker}', board '{board}', BIOS '{Read("BIOSVersion")}'");
                return model;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Device] model check failed: {ex.Message}");
                return null;
            }
        }
    }
}
