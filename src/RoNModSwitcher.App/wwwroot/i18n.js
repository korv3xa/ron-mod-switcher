export const SUPPORTED_LANGUAGES = [
  "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"
];

const LOCALE_CACHE = new Map();
let currentActiveLang = "en";

async function fetchLocaleJson(lang) {
  const res = await fetch(`./locales/${lang}.json`, { cache: "no-cache" });
  if (!res.ok) {
    throw new Error(`Failed to load locale '${lang}': ${res.status}`);
  }
  return await res.json();
}

export async function loadLocale(lang = "en") {
  if (!LOCALE_CACHE.has("en")) {
    try {
      LOCALE_CACHE.set("en", await fetchLocaleJson("en"));
    } catch {
      LOCALE_CACHE.set("en", {});
    }
  }

  const normalized = SUPPORTED_LANGUAGES.includes(lang) ? lang : "en";
  currentActiveLang = normalized;
  if (typeof document !== "undefined" && document.documentElement) {
    document.documentElement.lang = normalized;
  }

  if (normalized !== "en" && !LOCALE_CACHE.has(normalized)) {
    try {
      LOCALE_CACHE.set(normalized, await fetchLocaleJson(normalized));
    } catch {
      LOCALE_CACHE.set(normalized, {});
    }
  }

  return LOCALE_CACHE.get(normalized) || {};
}

export function hasTranslation(lang, key) {
  const dict = LOCALE_CACHE.get(lang);
  if (dict && Object.prototype.hasOwnProperty.call(dict, key)) return true;
  const en = LOCALE_CACHE.get("en");
  return Boolean(en && Object.prototype.hasOwnProperty.call(en, key));
}

export function formatT(lang, key, vars = {}) {
  const dict = LOCALE_CACHE.get(lang) || LOCALE_CACHE.get("en") || {};
  const fallback = LOCALE_CACHE.get("en") || {};
  let str = dict[key] ?? fallback[key] ?? key;
  for (const [k, v] of Object.entries(vars)) {
    str = str.replaceAll(`{${k}}`, String(v));
  }
  return str;
}

export function t(key, vars = {}) {
  return formatT(currentActiveLang, key, vars);
}
