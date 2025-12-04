using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Web;
using System.Web.Script.Serialization;
namespace TrOCR.Helper
{


    /// <summary>
    /// 单词翻译结果实体
    /// </summary>
    public class WordInfo
    {
        public string Word { get; set; }             // 原文
        public string Phonetic { get; set; }         // 音标/拼音
        public string MainTranslation { get; set; }  // 主要翻译结果 (兜底用)
        public List<WordDefinition> Definitions { get; set; } // 词典释义
        public List<string> Examples { get; set; }   // 双语例句

        public WordInfo()
        {
            Definitions = new List<WordDefinition>();
            Examples = new List<string>();
        }
    }

    public class WordDefinition
    {
        public string PartOfSpeech { get; set; } // 词性 (n. v. adj.)
        public List<string> Explanations { get; set; } // 对应释义词列表

        public WordDefinition()
        {
            Explanations = new List<string>();
        }
    }

    public class WordTranslator
    {
        /// <summary>
        /// 获取单词详细释义 (音标+词性+解释)
        /// </summary>
        public WordInfo TranslateWord(string text, string from, string to)
        {
            // 1. 设置 TLS 1.2 (Google 接口必须)
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls; }

            // 2. 构造 URL (完全复刻 JS 中的参数)
            string baseUrl = "https://translate.googleapis.com/translate_a/single";
            StringBuilder sb = new StringBuilder();
            sb.Append(baseUrl);
            sb.Append("?client=gtx");
            sb.Append("&dt=at&dt=bd&dt=ex&dt=ld&dt=md&dt=qca&dt=rw&dt=rm&dt=ss&dt=t"); // 各种数据类型
            sb.Append("&sl=" + from);
            sb.Append("&tl=" + to);
            sb.Append("&hl=" + to);
            sb.Append("&ie=UTF-8&oe=UTF-8&otf=1&ssel=0&tsel=0&kc=7");
            sb.Append("&q=" + HttpUtility.UrlEncode(text));

            // 3. 请求数据
            string jsonResponse = "";
            using (WebClient client = new WebClient())
            {
                client.Encoding = Encoding.UTF8;
                client.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                try
                {
                    jsonResponse = client.DownloadString(sb.ToString());
                }
                catch (Exception ex)
                {
                    // 如果请求出错，返回空对象或抛出异常
                    Console.WriteLine("请求失败: " + ex.Message);
                    return null;
                }
            }
            //Console.WriteLine(jsonResponse);
            // 4. 解析数据 (仅保留单词词典逻辑)
            return ParseWordData(jsonResponse, text);
            
        }

        /// <summary>
        /// 解析 Google 翻译返回的复杂 JSON (.NET 4.0 版本)
        /// </summary>
        private WordInfo ParseWordData(string json, string originalText)
        {
            WordInfo result = new WordInfo { Word = originalText };
            JavaScriptSerializer serializer = new JavaScriptSerializer();

            try
            {
                IList root = serializer.DeserializeObject(json) as IList;
                if (root == null) return result;

                // ==========================================
                // 1. 解析基础翻译和音标 (Root[0])
                // ==========================================
                if (root.Count > 0 && root[0] is IList arr0)
                {
                    StringBuilder sbMainTrans = new StringBuilder();

                    foreach (object item in arr0)
                    {
                        if (item is IList segment && segment.Count > 0)
                        {
                            // 拼接主要翻译 (例如长句会被切分)
                            sbMainTrans.Append(Convert.ToString(segment[0]));

                            // 尝试提取音标/拼音
                            // Google 格式通常是: [翻译, 原文, null, 拼音/音标, ...]
                            if (segment.Count > 3)
                            {
                                string possiblePhonetic = Convert.ToString(segment[3]);
                                if (!string.IsNullOrEmpty(possiblePhonetic))
                                {
                                    result.Phonetic = possiblePhonetic;
                                }
                            }
                        }
                    }
                    result.MainTranslation = sbMainTrans.ToString();
                }

                // ==========================================
                // 2. 解析词典释义 (Root[1]) - 核心数据
                // ==========================================
                if (root.Count > 1 && root[1] is IList arr1)
                {
                    foreach (object item in arr1)
                    {
                        if (item is IList entry && entry.Count > 1)
                        {
                            WordDefinition def = new WordDefinition();

                            // entry[0] 是词性 (noun, verb)
                            def.PartOfSpeech = Convert.ToString(entry[0]);

                            // entry[1] 是纯粹的释义词字符串列表 ["词1", "词2"]
                            // 相比 entry[2] 的深层嵌套，entry[1] 更直观，适合做单词列表
                            if (entry.Count > 1 && entry[1] is IList simpleTerms)
                            {
                                foreach (object term in simpleTerms)
                                {
                                    def.Explanations.Add(Convert.ToString(term));
                                }
                            }

                            // 如果 entry[1] 是空的，尝试从 entry[2] (深层解释) 抓取
                            if (def.Explanations.Count == 0 && entry.Count > 2 && entry[2] is IList complexTerms)
                            {
                                foreach (object complexItem in complexTerms)
                                {
                                    if (complexItem is IList deepItem && deepItem.Count > 0)
                                        def.Explanations.Add(Convert.ToString(deepItem[0]));
                                }
                            }

                            result.Definitions.Add(def);
                        }
                    }
                }

                // ==========================================
                // 3. 解析例句 (Root[13]) - 极有用的补充
                // ==========================================
                // 注意：Index 13 并不总是存在，且结构比较深
                if (root.Count > 13 && root[13] is IList arr13)
                {
                    // arr13[0] 包含了例句列表
                    if (arr13.Count > 0 && arr13[0] is IList exampleList)
                    {
                        foreach (object exItem in exampleList)
                        {
                            if (exItem is IList exDetail && exDetail.Count > 0)
                            {
                                // exDetail[0] 是例句原文，通常带有 <b> 标签
                                string sentence = Convert.ToString(exDetail[0]);
                                // 简单去除 HTML 标签 (如 <b>run</b>)
                                sentence = System.Text.RegularExpressions.Regex.Replace(sentence, "<.*?>", "");
                                result.Examples.Add(sentence);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 记录日志或处理
                // 在生产环境中，解析失败最好不要抛出异常，而是返回已解析的部分
                Console.WriteLine("JSON Parse Error: " + ex.Message);
            }

            return result;
        }
    }
}
