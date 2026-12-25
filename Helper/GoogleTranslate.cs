using System.Collections.Generic;

namespace TrOCR.Helper
{
    /// <summary>
    /// 单词翻译结果实体。
    /// </summary>
    public class WordInfo
    {
        public string Word { get; set; }
        public string Phonetic { get; set; }
        public string MainTranslation { get; set; }
        public List<WordDefinition> Definitions { get; set; }
        public List<string> Examples { get; set; }

        public WordInfo()
        {
            Definitions = new List<WordDefinition>();
            Examples = new List<string>();
        }
    }

    public class WordDefinition
    {
        public string PartOfSpeech { get; set; }
        public List<string> Explanations { get; set; }

        public WordDefinition()
        {
            Explanations = new List<string>();
        }
    }

    /// <summary>
    /// 兼容旧调用方式的薄壳：实际请求由 <see cref="TranslationService"/> 完成。
    /// </summary>
    public class WordTranslator
    {
        public WordInfo TranslateWord(string text, string from, string to)
        {
            TranslationResult result = TranslationService.TranslateWord(text, from, to);
            return result != null && result.Success ? result.Info : null;
        }
    }
}