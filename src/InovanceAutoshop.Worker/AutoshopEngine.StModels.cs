using System.Runtime.InteropServices;
using System.Xml.Linq;
using static InovanceAutoshop.Worker.NativeInterop;

namespace InovanceAutoshop.Worker;

public sealed unsafe partial class AutoshopEngine
{
    // The GUI registers PlcSeriesModel.xml before InitSysRes. Otherwise
    // GetFBMap can omit ST library FBs even when GetUDByName succeeds.
    private void RegisterStModelSeries(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return;
        var supportsSt = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetProcAddress(_hIm,
            "?g_IsSupportST@@YAHV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@Z");
        if (supportsSt == null || supportsSt(MakeByValCStringW(model)) != 0) return;

        string path = Path.Combine(AutoShopDir, "xml", "PlcSeriesModel.xml");
        if (!File.Exists(path)) return;
        var series = XDocument.Parse(File.ReadAllText(path, HcppContainer.GbkEncoding)).Root?.Elements()
            .FirstOrDefault(s => s.Elements().Any(m => m.Name.LocalName.Equals(model, StringComparison.OrdinalIgnoreCase)));
        if (series == null || series.Name.LocalName is not
            ("Easy500Series" or "Easy300Series" or "H5USeries" or "ITU7000Series")) return;

        var register = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetProcAddress(_hIm,
            "?g_SetAllH5UModel@@YAXPAV?$map@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@V?$vector@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@V?$allocator@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@std@@@std@@U?$less@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@4@V?$allocator@U?$pair@$$CBV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@V?$vector@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@V?$allocator@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@std@@@std@@@std@@@4@@std@@@Z");
        if (register == null || IntPtr.Size != 4)
            throw new NotSupportedException($"Cannot initialize the AutoShop ST model catalog for {model}.");

        string[] models = series.Elements().Select(m => m.Name.LocalName).Distinct().ToArray();
        RegisterNativeSeries(register, series.Name.LocalName, models);
        if (supportsSt(MakeByValCStringW(model)) == 0)
            throw new InvalidOperationException($"AutoShop did not recognize ST model {model} in {series.Name.LocalName}.");
    }

    // VC90 x86 std::map<CStringW, vector<CStringW>> with one series.
    // g_SetAllH5UModel copies the vector. Release the temporary input strings after the call.
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct SeriesMap
    {
        [FieldOffset(0)] public IntPtr Owner;
        [FieldOffset(24)] public IntPtr Head;
        [FieldOffset(28)] public int Count;
    }

    [StructLayout(LayoutKind.Explicit, Size = 44)]
    private struct SeriesNode
    {
        [FieldOffset(0)] public IntPtr Left;
        [FieldOffset(4)] public IntPtr Parent;
        [FieldOffset(8)] public IntPtr Right;
        [FieldOffset(12)] public IntPtr Key;
        [FieldOffset(16)] public IntPtr VectorOwner;
        [FieldOffset(28)] public IntPtr Begin;
        [FieldOffset(32)] public IntPtr End;
        [FieldOffset(36)] public IntPtr CapacityEnd;
        [FieldOffset(40)] public byte Black;
        [FieldOffset(41)] public byte IsNil;
    }

    private static void RegisterNativeSeries(delegate* unmanaged[Cdecl]<IntPtr, void> register,
        string series, string[] models)
    {
        SeriesMap map = default;
        SeriesNode head = default, node = default;
        map.Owner = (IntPtr)(&map);
        map.Head = (IntPtr)(&head);
        map.Count = 1;
        head.Black = head.IsNil = node.Black = 1;
        head.Left = head.Parent = head.Right = (IntPtr)(&node);
        node.Left = node.Parent = node.Right = map.Head;
        node.VectorOwner = (IntPtr)(&node.VectorOwner);
        fixed (IntPtr* values = new IntPtr[models.Length])
        {
            node.Begin = (IntPtr)values;
            node.End = node.CapacityEnd = (IntPtr)(values + models.Length);
            int initialized = 0;
            node.Key = MakeByValCStringW(series);
            try
            {
                for (; initialized < models.Length; initialized++)
                    values[initialized] = MakeByValCStringW(models[initialized]);
                register((IntPtr)(&map));
            }
            finally
            {
                for (int i = 0; i < initialized; i++) CStringDtorW((IntPtr)(values + i));
                CStringDtorW((IntPtr)(&node.Key));
            }
        }
    }
}
