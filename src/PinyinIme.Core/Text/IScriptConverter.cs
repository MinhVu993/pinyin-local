using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

/// <summary>
/// Converts Chinese text according to the active <see cref="ChineseScriptMode"/>.
/// </summary>
public interface IScriptConverter
{
    /// <summary>
    /// Converts <paramref name="text"/> to the target Chinese script specified by <paramref name="mode"/>.
    /// </summary>
    string Convert(string text, ChineseScriptMode mode);
}
