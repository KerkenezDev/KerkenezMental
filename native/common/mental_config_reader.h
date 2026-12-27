#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <shlobj.h>

#include <algorithm>
#include <cctype>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <string>
#include <vector>

namespace kmental::config {

struct MentalNativeConfig {
    std::wstring dataDir;
    std::string hotkey = "Ctrl+Alt+M";
    bool submitWithCtrlEnter = false;
    std::string language = "en";
    bool daemonEnabled = true;
    bool showTrayIcon = true;
};

inline std::wstring GetDefaultDataDir() {
    PWSTR appData = nullptr;
    std::wstring dir;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &appData)) && appData) {
        dir = appData;
        CoTaskMemFree(appData);
        dir += L"\\Kerkenez\\mental";
    }
    return dir;
}

inline std::wstring JoinPath(const std::wstring& dir, const std::wstring& name) {
    if (dir.empty()) return name;
    if (dir.back() == L'\\' || dir.back() == L'/') return dir + name;
    return dir + L"\\" + name;
}

inline std::wstring GetExecutableDirectory() {
    wchar_t buf[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return L".";
    std::wstring path(buf, len);
    size_t pos = path.find_last_of(L"\\/");
    return pos == std::wstring::npos ? L"." : path.substr(0, pos);
}

inline std::string TrimAscii(std::string s) {
    auto notSpace = [](unsigned char c) { return !std::isspace(c); };
    s.erase(s.begin(), std::find_if(s.begin(), s.end(), notSpace));
    s.erase(std::find_if(s.rbegin(), s.rend(), notSpace).base(), s.end());
    return s;
}

inline std::string ToLowerAscii(std::string s) {
    std::transform(s.begin(), s.end(), s.begin(), [](unsigned char c) {
        return static_cast<char>(std::tolower(c));
    });
    return s;
}

inline bool ParseHex4(const std::string& s, size_t pos, uint32_t& outVal) {
    if (pos + 4 > s.size()) return false;
    uint32_t val = 0;
    for (size_t i = 0; i < 4; ++i) {
        char c = s[pos + i];
        val <<= 4;
        if (c >= '0' && c <= '9') val |= static_cast<uint32_t>(c - '0');
        else if (c >= 'a' && c <= 'f') val |= static_cast<uint32_t>(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') val |= static_cast<uint32_t>(c - 'A' + 10);
        else return false;
    }
    outVal = val;
    return true;
}

inline void AppendUtf8CodePoint(std::string& out, uint32_t cp) {
    if (cp <= 0x7F) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FF) {
        out.push_back(static_cast<char>(0xC0 | ((cp >> 6) & 0x1F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
        out.push_back(static_cast<char>(0xE0 | ((cp >> 12) & 0x0F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0x10FFFF) {
        out.push_back(static_cast<char>(0xF0 | ((cp >> 18) & 0x07)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

inline bool ExtractJsonStringField(const std::string& json, const char* field, std::string& outVal) {
    std::string needle = std::string("\"") + field + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + needle.size());
    if (pos == std::string::npos) return false;
    ++pos;
    while (pos < json.size() && std::isspace(static_cast<unsigned char>(json[pos]))) ++pos;
    if (pos >= json.size() || json[pos] != '"') return false;
    ++pos;
    std::string result;
    while (pos < json.size() && json[pos] != '"') {
        if (json[pos] == '\\' && pos + 1 < json.size()) {
            char esc = json[++pos];
            switch (esc) {
                case '"':  result.push_back('"'); ++pos; break;
                case '\\': result.push_back('\\'); ++pos; break;
                case '/':  result.push_back('/'); ++pos; break;
                case 'b':  result.push_back('\b'); ++pos; break;
                case 'f':  result.push_back('\f'); ++pos; break;
                case 'n':  result.push_back('\n'); ++pos; break;
                case 'r':  result.push_back('\r'); ++pos; break;
                case 't':  result.push_back('\t'); ++pos; break;
                case 'u': {
                    uint32_t cp = 0;
                    if (ParseHex4(json, pos + 1, cp)) {
                        pos += 5;
                        if (cp >= 0xD800 && cp <= 0xDBFF && pos + 6 <= json.size() &&
                            json[pos] == '\\' && json[pos + 1] == 'u') {
                            uint32_t low = 0;
                            if (ParseHex4(json, pos + 2, low) && low >= 0xDC00 && low <= 0xDFFF) {
                                cp = 0x10000 + (((cp - 0xD800) << 10) | (low - 0xDC00));
                                pos += 6;
                            }
                        }
                        AppendUtf8CodePoint(result, cp);
                    } else {
                        result.push_back(esc);
                        ++pos;
                    }
                    break;
                }
                default:
                    result.push_back(esc);
                    ++pos;
                    break;
            }
        } else {
            result.push_back(json[pos++]);
        }
    }
    outVal = result;
    return true;
}

inline bool ExtractJsonBoolField(const std::string& json, const char* field, bool& outVal) {
    std::string needle = std::string("\"") + field + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + needle.size());
    if (pos == std::string::npos) return false;
    ++pos;
    while (pos < json.size() && std::isspace(static_cast<unsigned char>(json[pos]))) ++pos;
    if (json.compare(pos, 4, "true") == 0) {
        outVal = true;
        return true;
    }
    if (json.compare(pos, 5, "false") == 0) {
        outVal = false;
        return true;
    }
    return false;
}

inline MentalNativeConfig LoadConfig(const std::wstring& dataDirOverride) {
    MentalNativeConfig cfg;
    cfg.dataDir = dataDirOverride.empty() ? GetDefaultDataDir() : dataDirOverride;

    std::wstring configPath = JoinPath(cfg.dataDir, L"config.json");
    std::ifstream ifs(configPath.c_str(), std::ios::binary);
    if (!ifs.is_open()) return cfg;

    std::ostringstream oss;
    oss << ifs.rdbuf();
    std::string json = oss.str();

    ExtractJsonStringField(json, "hotkey", cfg.hotkey);
    ExtractJsonBoolField(json, "submit_with_ctrl_enter", cfg.submitWithCtrlEnter);
    ExtractJsonStringField(json, "language", cfg.language);
    ExtractJsonBoolField(json, "daemon_enabled", cfg.daemonEnabled);
    ExtractJsonBoolField(json, "daemon_show_tray_icon", cfg.showTrayIcon);
    return cfg;
}

inline bool ParseHotkeyCombo(const std::string& combo, UINT& outMods, UINT& outVk) {
    UINT mods = MOD_NOREPEAT;
    UINT vk = 0;

    std::string token;
    std::istringstream iss(combo);
    while (std::getline(iss, token, '+')) {
        std::string t = ToLowerAscii(TrimAscii(token));
        if (t.empty()) continue;

        if (t == "ctrl" || t == "control") {
            mods |= MOD_CONTROL;
        } else if (t == "alt") {
            mods |= MOD_ALT;
        } else if (t == "shift") {
            mods |= MOD_SHIFT;
        } else if (t == "win" || t == "meta" || t == "super") {
            mods |= MOD_WIN;
        } else if (t == "space") {
            vk = VK_SPACE;
        } else if (t.size() == 1 && ((t[0] >= 'a' && t[0] <= 'z') || (t[0] >= '0' && t[0] <= '9'))) {
            vk = static_cast<UINT>(std::toupper(static_cast<unsigned char>(t[0])));
        } else if (t.size() >= 2 && t[0] == 'f') {
            int fnum = std::atoi(t.c_str() + 1);
            if (fnum >= 1 && fnum <= 24) {
                vk = static_cast<UINT>(VK_F1 + (fnum - 1));
            } else {
                return false;
            }
        } else {
            return false;
        }
    }

    if (vk == 0) return false;
    outMods = mods;
    outVk = vk;
    return true;
}

inline uint32_t Fnv1a32(const std::wstring& s) {
    uint32_t hash = 2166136261u;
    for (wchar_t ch : s) {
        hash ^= static_cast<uint32_t>(ch);
        hash *= 16777619u;
    }
    return hash;
}

inline std::wstring Utf8ToWide(const char* utf8, size_t len) {
    if (!utf8 || len == 0) return {};
    int needed = MultiByteToWideChar(CP_UTF8, 0, utf8, static_cast<int>(len), nullptr, 0);
    if (needed <= 0) return {};
    std::wstring wide(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8, static_cast<int>(len), wide.data(), needed);
    return wide;
}

inline std::string WideToUtf8(const wchar_t* wide, size_t len) {
    if (!wide || len == 0) return {};
    int needed = WideCharToMultiByte(CP_UTF8, 0, wide, static_cast<int>(len), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return {};
    std::string utf8(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide, static_cast<int>(len), utf8.data(), needed, nullptr, nullptr);
    return utf8;
}

} // namespace kmental::config
