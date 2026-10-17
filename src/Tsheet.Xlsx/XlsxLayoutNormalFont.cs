using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>★(利用者側の AI の報告「LibreOffice で無編集のまま保存すると列幅が約 9% ずつ縮む」
/// 2026-09-23): ブックの「標準」スタイルの書体を、生成と読み戻しの間で受け渡す。
///
/// ★ 列幅の数値の単位は「標準」の書体の数字 1 文字分である。LibreOffice(日本語環境)は「標準」が
/// Calibri の xlsx を保存する時に、「標準」を日本語用の既定書体(実測 Noto Sans JP)に替え、★ 画面上の幅は
/// 保ったまま、列幅の数値を新しい単位で書き直す(比 0.910)。★ tsheet がそれを「列幅の変更」として
/// 記録し、次の生成でまた Calibri を「標準」にすると、同じ数値が狭く表示される ∴ 開く度に縮んでいた。
/// ★ 列幅の数値と「標準」の書体は組で意味を持つ ∴ 読み戻しでは「標準」の書体も拾って bookfont /
/// booksize に記録する。そうすれば次の生成は LibreOffice が保存した時と同じ組になり、縮みは 1 回で止まる。
///
/// ★ 「替えたか」は、tsheet がその同じ xlsx に書いた値(このプロパティ)と比べて決める。プロパティが無い
/// xlsx(この修正の前の版が作った物 —— 宣言に関わらず「標準」は Calibri 11 だった)では何も拾わない。</summary>
internal static class XlsxLayoutNormalFont
{
    private const string PropertyName = "tsheet:normal-font";

    internal static (string Name, string Size) Effective(string? bookFont, string? bookSize) =>
        (bookFont ?? XlsxLayoutStyleAttributes.DefaultBookFontName,
         bookSize is not null && LayoutNumber.TryParse(bookSize, out double v) ? LayoutNumber.Format(v) : XlsxLayoutStyleAttributes.DefaultBookFontSizeText);

    internal static void Embed(XLWorkbook workbook, string? bookFont, string? bookSize)
    {
        (string name, string size) = Effective(bookFont, bookSize);
        workbook.CustomProperties.Add(PropertyName, name + "\t" + size);
    }

    /// <summary>「標準」がエディタに替えられていれば、新しい bookfont / booksize(既定と同じなら null)を
    /// 返す。替えられていない・判断できない時は <see langword="null"/>。</summary>
    internal static (string? BookFont, string? BookSize)? Changed(XLWorkbook workbook, byte[] xlsxBytes)
    {
        string? written = workbook.CustomProperties.FirstOrDefault(p => p.Name == PropertyName)?.GetValue<string>();
        if (written is null)
        {
            return null;
        }

        (string? rawName, double? rawSize) = XlsxLayoutRawXml.BookDefaultFont(XlsxPackage.StylesXml(xlsxBytes));
        if (rawName is null || rawSize is null)
        {
            return null;
        }

        string rawSizeText = LayoutNumber.Format(rawSize.Value);
        if (written == rawName + "\t" + rawSizeText)
        {
            return null;
        }

        return (rawName == XlsxLayoutStyleAttributes.DefaultBookFontName ? null : rawName,
                rawSizeText == XlsxLayoutStyleAttributes.DefaultBookFontSizeText ? null : rawSizeText);
    }
}
