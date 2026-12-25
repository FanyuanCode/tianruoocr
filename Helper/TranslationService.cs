using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web;
using Newtonsoft.Json.Linq;

namespace TrOCR.Helper
{
    /// <summary>
    /// 谷歌翻译请求结果。保留明确的错误原因，便于界面给出可操作提示。
    /// </summary>
    public sealed class TranslationResult
    {
        public bool Success { get; set; }
        public string Text { get; set; }
        public string ErrorMessage { get; set; }
        public string Provider { get; set; }
        public WordInfo Info { get; set; }

        public TranslationResult()
        {
            Text = string.Empty;
            ErrorMessage = string.Empty;
            Provider = string.Empty;
        }
    }

    /// <summary>
    /// 谷歌免费翻译服务：使用当前可用的 dict-chrome-ex 客户端，
    /// 支持词典、例句、长文本分块、超时、有限重试、端点回退和代理配置。
    /// </summary>
    public static class TranslationService
    {
        private const int RequestTimeoutMilliseconds = 5500;
        private const int MaxDictionaryTextLength = 80;
        private const int MaxChunkLength = 420;

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private static readonly string[] SingleEndpoints =
        {
            "https://translate.googleapis.com/translate_a/single",
            "https://translate.google.com/translate_a/single"
        };

        private const string SimpleFallbackEndpoint =
            "https://clients5.google.com/translate_a/t";

        static TranslationService()
        {
            try
            {
                // 谷歌接口要求 TLS 1.2；兼容旧系统上默认未启用 TLS 1.2 的情况。
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch
            {
                // 某些受限环境不允许修改全局协议设置，后续请求仍会使用系统默认值。
            }
        }

        public static bool IsAvailable { get { return true; } }

        public static TranslationResult TranslateText(string text, string from, string to)
        {
            return Translate(text, from, to, false);
        }

        public static TranslationResult TranslateWord(string text, string from, string to)
        {
            return Translate(text, from, to, true);
        }

        public static TranslationResult Translate(string text, string from, string to, bool includeDictionary)
        {
            var result = new TranslationResult();
            if (string.IsNullOrWhiteSpace(text))
            {
                result.ErrorMessage = "没有可翻译的文本。";
                return result;
            }

            string normalizedText = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            string source = NormalizeLanguageCode(from);
            string target = NormalizeLanguageCode(to);
            bool dictionaryEligible = includeDictionary
                && normalizedText.Length <= MaxDictionaryTextLength
                && normalizedText.IndexOf('\n') < 0;

            if (dictionaryEligible)
            {
                WordInfo info;
                string error;
                string provider;
                if (TryRequestText(normalizedText, source, target, true, out info, out error, out provider))
                {
                    result.Success = true;
                    result.Info = info;
                    result.Text = info.MainTranslation ?? string.Empty;
                    result.Provider = provider;
                    return result;
                }

                result.ErrorMessage = error;
                return result;
            }

            var paragraphs = normalizedText.Split(new[] { '\n' }, StringSplitOptions.None);
            var translatedParagraphs = new List<string>();
            string firstProvider = string.Empty;

            for (int p = 0; p < paragraphs.Length; p++)
            {
                string paragraph = paragraphs[p];
                if (paragraph.Length == 0)
                {
                    translatedParagraphs.Add(string.Empty);
                    continue;
                }

                List<string> pieces = SplitParagraph(paragraph, MaxChunkLength);
                var paragraphBuilder = new StringBuilder();
                for (int i = 0; i < pieces.Count; i++)
                {
                    WordInfo info;
                    string error;
                    string provider;
                    if (!TryRequestText(pieces[i], source, target, false, out info, out error, out provider))
                    {
                        result.ErrorMessage = error;
                        return result;
                    }

                    if (string.IsNullOrEmpty(firstProvider))
                    {
                        firstProvider = provider;
                    }

                    paragraphBuilder.Append(info.MainTranslation ?? string.Empty);
                    if (i < pieces.Count - 1 && LooksWestern(paragraph))
                    {
                        paragraphBuilder.Append(' ');
                    }
                }
                translatedParagraphs.Add(paragraphBuilder.ToString());
            }

            result.Success = true;
            result.Text = string.Join("\n", translatedParagraphs.ToArray());
            result.Info = new WordInfo
            {
                Word = text,
                MainTranslation = result.Text
            };
            result.Provider = firstProvider;
            return result;
        }

        private static string NormalizeLanguageCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return "auto";
            }

            string value = code.Trim().Replace('_', '-').ToLowerInvariant();
            if (value == "zh" || value == "zh-cn" || value == "zh-hans" || value == "zh-chs")
            {
                return "zh-CN";
            }
            if (value == "zh-tw" || value == "zh-hant" || value == "zh-cht")
            {
                return "zh-TW";
            }
            return value;
        }

        private static bool TryRequestText(string text, string from, string to, bool includeDictionary,
            out WordInfo info, out string error, out string provider)
        {
            info = null;
            error = string.Empty;
            provider = string.Empty;

            // Google 的 q 参数使用 application/x-www-form-urlencoded；空格编码为 + 比 %20 更兼容。
            string encodedText = Uri.EscapeDataString(text).Replace("%20", "+");
            string dictionaryParams = includeDictionary ? "&dt=t&dt=bd&dt=ex" : "&dt=t";
            string commonParams = "&client=dict-chrome-ex&sl=" + from + "&tl=" + to
                + dictionaryParams + "&hl=" + to + "&ie=UTF-8&oe=UTF-8&q=" + encodedText;

            var candidates = new List<string>();
            for (int i = 0; i < SingleEndpoints.Length; i++)
            {
                candidates.Add(SingleEndpoints[i] + "?" + commonParams.TrimStart('&'));
            }
            candidates.Add(SimpleFallbackEndpoint + "?client=dict-chrome-ex&sl=" + from + "&tl=" + to
                + "&q=" + encodedText);

            string lastError = "谷歌翻译暂时不可用。";
            bool canRepeat = false;

            // 先依次走三个端点；全部失效且属于临时错误时，再小退避重试一轮。
            for (int round = 0; round < 2; round++)
            {
                bool allPermanentFailures = true;
                for (int i = 0; i < candidates.Count; i++)
                {
                    string json;
                    string requestError;
                    bool retryable;
                    if (!ExecuteRequest(candidates[i], out json, out requestError, out retryable))
                    {
                        lastError = requestError;
                        if (retryable)
                        {
                            allPermanentFailures = false;
                        }
                        continue;
                    }

                    WordInfo parsed;
                    if (!TryParseResponse(json, text, includeDictionary, out parsed))
                    {
                        lastError = "谷歌翻译返回了无法解析的数据。";
                        allPermanentFailures = false;
                        continue;
                    }

                    info = parsed;
                    provider = i < SingleEndpoints.Length ? SingleEndpoints[i] : SimpleFallbackEndpoint;
                    return true;
                }

                canRepeat = !allPermanentFailures;
                if (round == 0 && canRepeat)
                {
                    Thread.Sleep(350);
                    continue;
                }
                break;
            }

            error = lastError;
            return false;
        }

        private static bool ExecuteRequest(string url, out string json, out string error, out bool retryable)
        {
            json = string.Empty;
            error = string.Empty;
            retryable = true;

            HttpWebRequest request = null;
            try
            {
                request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = RequestTimeoutMilliseconds;
                request.ReadWriteTimeout = RequestTimeoutMilliseconds;
                request.UserAgent = UserAgent;
                request.Accept = "application/json,text/plain,*/*";
                request.Headers["Accept-Language"] = "zh-CN,zh;q=0.9,en;q=0.7";
                request.Referer = "https://translate.google.com/";
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.KeepAlive = true;
                ApplyConfiguredProxy(request);

                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    if (stream == null)
                    {
                        error = "谷歌翻译没有返回数据。";
                        return false;
                    }

                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        json = reader.ReadToEnd();
                    }
                }

                if (string.IsNullOrWhiteSpace(json))
                {
                    error = "谷歌翻译返回了空响应。";
                    return false;
                }

                return true;
            }
            catch (WebException ex)
            {
                var httpResponse = ex.Response as HttpWebResponse;
                if (httpResponse != null)
                {
                    int code = (int)httpResponse.StatusCode;
                    if (code == 429)
                    {
                        error = "谷歌翻译请求过于频繁（HTTP 429），已自动重试，请稍后再试。";
                        retryable = true;
                    }
                    else if (code == 403 || code == 401)
                    {
                        error = "谷歌翻译拒绝了当前请求（HTTP " + code + "），请检查代理或稍后再试。";
                        retryable = false;
                    }
                    else if (code >= 500)
                    {
                        error = "谷歌翻译服务暂时不可用（HTTP " + code + "）。";
                        retryable = true;
                    }
                    else
                    {
                        error = "谷歌翻译请求失败（HTTP " + code + "）。";
                        retryable = false;
                    }
                    try { httpResponse.Close(); } catch { }
                }
                else
                {
                    switch (ex.Status)
                    {
                        case WebExceptionStatus.Timeout:
                            error = "谷歌翻译请求超时（" + (RequestTimeoutMilliseconds / 1000) + " 秒）。";
                            retryable = true;
                            break;
                        case WebExceptionStatus.TrustFailure:
                        case WebExceptionStatus.SecureChannelFailure:
                            error = "TLS/证书校验失败，请检查系统时间、证书或代理软件。";
                            retryable = false;
                            break;
                        case WebExceptionStatus.NameResolutionFailure:
                        case WebExceptionStatus.ProxyNameResolutionFailure:
                            error = "无法解析谷歌翻译服务器地址，请检查网络或代理设置。";
                            retryable = false;
                            break;
                        case WebExceptionStatus.ConnectFailure:
                            error = "无法连接谷歌翻译，请检查网络或代理设置。";
                            retryable = true;
                            break;
                        default:
                            error = "网络请求失败：" + ex.Message;
                            retryable = true;
                            break;
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                error = "网络请求失败：" + ex.Message;
                retryable = true;
                return false;
            }
            finally
            {
                if (request != null)
                {
                    try { request.Abort(); } catch { }
                }
            }
        }

        private static void ApplyConfiguredProxy(HttpWebRequest request)
        {
            string proxyType = GetConfigValue("代理", "代理类型", "系统代理");
            if (proxyType == "不使用代理")
            {
                request.Proxy = null;
                return;
            }

            if (proxyType != "自定义代理")
            {
                // 保持系统代理行为。
                return;
            }

            string server = GetConfigValue("代理", "服务器", string.Empty).Trim();
            string portText = GetConfigValue("代理", "端口", string.Empty).Trim();
            int port;
            if (string.IsNullOrEmpty(server) || !int.TryParse(portText, out port) || port <= 0 || port > 65535)
            {
                request.Proxy = null;
                return;
            }

            string address = server;
            if (address.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                address = "http://" + address;
            }
            address = address.TrimEnd('/') + ":" + port;

            var proxy = new WebProxy(address);
            if (GetConfigValue("代理", "需要密码", "False") == "True")
            {
                string account = GetConfigValue("代理", "服务器账号", string.Empty);
                string password = GetConfigValue("代理", "服务器密码", string.Empty);
                proxy.Credentials = new NetworkCredential(account, password);
            }
            request.Proxy = proxy;
        }

        private static string GetConfigValue(string section, string key, string defaultValue)
        {
            try
            {
                string value = IniHelper.GetValue(section, key);
                if (value == "发生错误")
                {
                    return defaultValue;
                }
                return value;
            }
            catch
            {
                return defaultValue;
            }
        }

        private static List<string> SplitParagraph(string paragraph, int maxLength)
        {
            var pieces = new List<string>();
            if (paragraph.Length <= maxLength)
            {
                pieces.Add(paragraph);
                return pieces;
            }

            int offset = 0;
            while (offset < paragraph.Length)
            {
                int remaining = paragraph.Length - offset;
                int take = Math.Min(maxLength, remaining);
                if (remaining > maxLength)
                {
                    int searchStart = offset + maxLength / 2;
                    int searchLength = maxLength - maxLength / 2;
                    int cut = paragraph.LastIndexOfAny(
                        new[] { ' ', '\t', ',', ';', '.', '!', '?', '，', '；', '。', '！', '？', '：', ':' },
                        offset + maxLength - 1, searchLength);
                    if (cut >= searchStart)
                    {
                        take = cut - offset + 1;
                    }
                }

                string piece = paragraph.Substring(offset, take).Trim();
                if (piece.Length > 0)
                {
                    pieces.Add(piece);
                }
                offset += take;
                while (offset < paragraph.Length && char.IsWhiteSpace(paragraph[offset]))
                {
                    offset++;
                }
            }
            return pieces;
        }

        private static bool LooksWestern(string text)
        {
            int asciiLetters = 0;
            int cjk = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) asciiLetters++;
                else if (c >= 0x4E00 && c <= 0x9FFF) cjk++;
            }
            return asciiLetters >= cjk;
        }

        private static bool TryParseResponse(string json, string originalText, bool includeDictionary, out WordInfo info)
        {
            info = null;
            try
            {
                JToken root = JToken.Parse(json);
                var result = new WordInfo { Word = originalText };
                var mainBuilder = new StringBuilder();

                JArray rootArray = root as JArray;
                if (rootArray == null || rootArray.Count == 0)
                {
                    return false;
                }

                JToken first = rootArray[0];
                if (first.Type == JTokenType.String)
                {
                    mainBuilder.Append(first.Value<string>());
                }
                else
                {
                    JArray segments = first as JArray;
                    if (segments != null)
                    {
                        for (int i = 0; i < segments.Count; i++)
                        {
                            JToken segment = segments[i];
                            if (segment.Type == JTokenType.String)
                            {
                                mainBuilder.Append(segment.Value<string>());
                            }
                            else if (segment is JArray)
                            {
                                JArray segmentArray = (JArray)segment;
                                if (segmentArray.Count > 0 && segmentArray[0].Type == JTokenType.String)
                                {
                                    mainBuilder.Append(segmentArray[0].Value<string>());
                                }
                                if (string.IsNullOrEmpty(result.Phonetic) && segmentArray.Count > 3
                                    && segmentArray[3].Type == JTokenType.String)
                                {
                                    result.Phonetic = segmentArray[3].Value<string>();
                                }
                                if (string.IsNullOrEmpty(result.Phonetic) && segmentArray.Count > 1
                                    && segmentArray[1].Type == JTokenType.String && segmentArray.Count == 2)
                                {
                                    // clients5 的简单响应可能为 ["译文","检测语言"]，不把语言码当音标。
                                }
                            }
                        }
                    }
                }

                result.MainTranslation = HttpUtility.HtmlDecode(mainBuilder.ToString()).Trim();

                if (includeDictionary && rootArray.Count > 1)
                {
                    ParseDefinitions(rootArray[1] as JArray, result.Definitions);
                }

                if (rootArray.Count > 13)
                {
                    ParseExamples(rootArray[13] as JArray, result.Examples);
                    TryParseExampleContainer(rootArray[13] as JArray, result.Examples);
                }

                if (includeDictionary && result.Examples.Count == 0)
                {
                    // 谷歌偶尔改变例句所在下标，在常见区间中按结构兜底搜索。
                    int limit = Math.Min(rootArray.Count, 20);
                    for (int i = 2; i < limit && result.Examples.Count == 0; i++)
                    {
                        ParseExamples(rootArray[i] as JArray, result.Examples);
                        TryParseExampleContainer(rootArray[i] as JArray, result.Examples);
                    }
                }

                if (string.IsNullOrEmpty(result.MainTranslation) && result.Definitions.Count == 0)
                {
                    return false;
                }

                if (string.IsNullOrEmpty(result.MainTranslation) && result.Definitions.Count > 0)
                {
                    var fallback = new StringBuilder();
                    for (int i = 0; i < result.Definitions.Count; i++)
                    {
                        if (i > 0) fallback.Append("; ");
                        fallback.Append(string.Join(", ", result.Definitions[i].Explanations.ToArray()));
                    }
                    result.MainTranslation = fallback.ToString();
                }

                info = result;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ParseDefinitions(JArray dictionary, List<WordDefinition> output)
        {
            if (dictionary == null)
            {
                return;
            }

            for (int i = 0; i < dictionary.Count; i++)
            {
                JArray entry = dictionary[i] as JArray;
                if (entry == null || entry.Count < 2)
                {
                    continue;
                }

                var definition = new WordDefinition();
                if (entry[0].Type == JTokenType.String)
                {
                    definition.PartOfSpeech = entry[0].Value<string>().Trim();
                }

                JArray simpleTerms = entry[1] as JArray;
                if (simpleTerms != null)
                {
                    for (int j = 0; j < simpleTerms.Count; j++)
                    {
                        JToken term = simpleTerms[j];
                        if (term.Type == JTokenType.String)
                        {
                            string value = term.Value<string>().Trim();
                            if (value.Length > 0) definition.Explanations.Add(value);
                        }
                        else if (term is JArray && ((JArray)term).Count > 0 && ((JArray)term)[0].Type == JTokenType.String)
                        {
                            string value = ((JArray)term)[0].Value<string>().Trim();
                            if (value.Length > 0) definition.Explanations.Add(value);
                        }
                    }
                }

                if (definition.Explanations.Count == 0 && entry.Count > 2)
                {
                    JArray complex = entry[2] as JArray;
                    if (complex != null)
                    {
                        for (int j = 0; j < complex.Count; j++)
                        {
                            JArray deep = complex[j] as JArray;
                            if (deep != null && deep.Count > 0 && deep[0].Type == JTokenType.String)
                            {
                                string value = deep[0].Value<string>().Trim();
                                if (value.Length > 0) definition.Explanations.Add(value);
                            }
                        }
                    }
                }

                if (definition.Explanations.Count > 0)
                {
                    output.Add(definition);
                }
            }
        }

        private static void ParseExamples(JArray container, List<string> output)
        {
            if (container == null)
            {
                return;
            }

            for (int i = 0; i < container.Count; i++)
            {
                JArray item = container[i] as JArray;
                if (item == null || item.Count == 0)
                {
                    continue;
                }

                if (item[0].Type == JTokenType.String)
                {
                    AddExample(item[0].Value<string>(), output);
                    continue;
                }

                JArray nested = item[0] as JArray;
                if (nested != null)
                {
                    for (int j = 0; j < nested.Count; j++)
                    {
                        JArray nestedExample = nested[j] as JArray;
                        if (nestedExample != null && nestedExample.Count > 0 && nestedExample[0].Type == JTokenType.String)
                        {
                            AddExample(nestedExample[0].Value<string>(), output);
                        }
                    }
                }
            }
        }

        private static void TryParseExampleContainer(JArray container, List<string> output)
        {
            if (container == null || container.Count == 0)
            {
                return;
            }

            // 真正的例句容器可能形如 [[["英文例句", null, ...], ...]] 或 [["英文例句", null, ...], ...]。
            ParseExamples(container, output);
            JArray firstNested = container[0] as JArray;
            if (firstNested != null && firstNested.Count > 0 && firstNested[0] is JArray)
            {
                ParseExamples(firstNested, output);
            }
        }

        private static void AddExample(string raw, List<string> output)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            string sentence = Regex.Replace(raw, "<.*?>", string.Empty);
            sentence = HttpUtility.HtmlDecode(sentence).Trim();
            if (sentence.Length == 0)
            {
                return;
            }
            for (int i = 0; i < output.Count; i++)
            {
                if (string.Equals(output[i], sentence, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            output.Add(sentence);
        }
    }
}
