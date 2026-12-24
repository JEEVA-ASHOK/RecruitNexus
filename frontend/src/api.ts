export const API_BASE_URL = import.meta.env.VITE_API_BASE_URL || 'http://localhost:5000/api';

function getHeaders(isMultipart = false): HeadersInit {
  const token = localStorage.getItem('token');
  const headers: Record<string, string> = {};
  
  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }
  
  if (!isMultipart) {
    headers['Content-Type'] = 'application/json';
  }
  
  return headers;
}

export async function apiRequest<T = any>(
  endpoint: string,
  method: 'GET' | 'POST' | 'PUT' | 'DELETE' = 'GET',
  body?: any,
  isMultipart = false
): TaskResult<T> {
  const url = `${API_BASE_URL}${endpoint}`;
  const isFormData = (typeof FormData !== 'undefined' && body instanceof FormData) || isMultipart;
  
  const options: RequestInit = {
    method,
    headers: getHeaders(isFormData),
  };
  
  if (body) {
    options.body = isFormData ? body : JSON.stringify(body);
  }
  
  try {
    const response = await fetch(url, options);
    
    if (response.status === 401) {
      localStorage.removeItem('token');
      localStorage.removeItem('user');
      window.location.href = '/login';
      throw new Error('Session expired. Please login again.');
    }
    
    const text = await response.text();
    let data: any = null;
    if (text && text.trim().length > 0) {
      try {
        data = JSON.parse(text);
      } catch (e) {
        data = { message: text };
      }
    }
    
    if (!response.ok) {
      const errorMsg = data && data.message ? data.message : `HTTP ${response.status} ${response.statusText}`;
      throw new Error(errorMsg);
    }
    return { data: data as T, error: null };
  } catch (error: any) {
    return { data: null as any, error: error.message || 'Network error' };
  }
}

type TaskResult<T> = Promise<{
  data: T;
  error: string | null;
}>;

export async function apiFetchBlob(
  endpoint: string,
  signal?: AbortSignal
): Promise<{ blob: Blob | null; contentType: string | null; error: string | null; status?: number }> {
  const url = `${API_BASE_URL}${endpoint}`;
  const token = localStorage.getItem('token');
  const headers: Record<string, string> = {};

  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  try {
    const response = await fetch(url, {
      method: 'GET',
      headers,
      signal,
    });

    if (response.status === 401) {
      localStorage.removeItem('token');
      localStorage.removeItem('user');
      clearOwnProfilePhotoCache();
      window.location.href = '/login';
      throw new Error('Session expired. Please login again.');
    }

    if (!response.ok) {
      let errorMsg = '';
      const text = await response.text();
      if (text && text.trim().length > 0) {
        try {
          const parsed = JSON.parse(text);
          if (parsed && parsed.message) {
            errorMsg = parsed.message;
          }
        } catch {
          errorMsg = text;
        }
      }
      if (!errorMsg) {
        if (response.status === 403) {
          errorMsg = 'You are not authorized to access this resource.';
        } else if (response.status === 404) {
          errorMsg = 'Requested file was not found.';
        } else {
          errorMsg = `HTTP ${response.status} ${response.statusText}`;
        }
      }
      return { blob: null, contentType: null, error: errorMsg, status: response.status };
    }

    const blob = await response.blob();
    const contentType = response.headers.get('content-type');
    return { blob, contentType, error: null, status: response.status };
  } catch (error: any) {
    if (error?.name === 'AbortError') {
      return { blob: null, contentType: null, error: null };
    }
    return { blob: null, contentType: null, error: error?.message || 'Network error' };
  }
}

let cachedPhotoSessionKey: string | null = null;
let cachedPhotoBlob: Blob | null | undefined = undefined;
let inflightPhotoRequest: Promise<Blob | null> | null = null;

function getCurrentPhotoSessionKey(): string | null {
  const token = localStorage.getItem('token');
  const userJson = localStorage.getItem('user');
  if (!token || !userJson) return null;
  try {
    const uObj = JSON.parse(userJson);
    const uId = uObj?.id || uObj?.userId;
    return uId ? `${uId}:${token}` : null;
  } catch {
    return null;
  }
}

export function setOwnProfilePhotoBlob(blob: Blob | null): void {
  const key = getCurrentPhotoSessionKey();
  cachedPhotoSessionKey = key;
  cachedPhotoBlob = blob;
  inflightPhotoRequest = null;
}

export function clearOwnProfilePhotoCache(): void {
  cachedPhotoSessionKey = null;
  cachedPhotoBlob = undefined;
  inflightPhotoRequest = null;
}

export async function fetchOwnProfilePhotoBlob(forceRefresh = false): Promise<Blob | null> {
  const sessionKey = getCurrentPhotoSessionKey();
  if (!sessionKey) {
    clearOwnProfilePhotoCache();
    return null;
  }

  if (cachedPhotoSessionKey !== sessionKey) {
    cachedPhotoSessionKey = sessionKey;
    cachedPhotoBlob = undefined;
    inflightPhotoRequest = null;
  }

  if (!forceRefresh && cachedPhotoBlob !== undefined) {
    return cachedPhotoBlob;
  }

  if (!forceRefresh && inflightPhotoRequest) {
    return inflightPhotoRequest;
  }

  const requestPromise = (async () => {
    const { blob, status } = await apiFetchBlob('/auth/profile/photo');
    if (cachedPhotoSessionKey !== sessionKey) {
      return null;
    }
    if (blob) {
      cachedPhotoBlob = blob;
      return blob;
    }
    if (status === 404) {
      cachedPhotoBlob = null;
    }
    return null;
  })().finally(() => {
    if (inflightPhotoRequest === requestPromise) {
      inflightPhotoRequest = null;
    }
  });

  inflightPhotoRequest = requestPromise;
  return requestPromise;
}

export async function translateText(text: string, targetLanguage: string): Promise<string> {
  if (!text || !targetLanguage || targetLanguage === 'English') return text;
  
  // 1. Try backend Gemini API translation first
  const { data, error } = await apiRequest('/ai/translate', 'POST', { text, targetLanguage });
  if (!error && data && data.translatedText && !data.translatedText.startsWith('[Mock Translation')) {
    return data.translatedText;
  }
  
  // 2. Fallback to free Google Translate API if backend is in Mock/Demo mode or offline
  try {
    const langCodes: Record<string, string> = {
      'Tamil': 'ta',
      'Hindi': 'hi',
      'Spanish': 'es',
      'French': 'fr',
      'German': 'de',
      'Telugu': 'te',
      'Malayalam': 'ml',
      'Kannada': 'kn',
      'English': 'en'
    };
    const tl = langCodes[targetLanguage] || 'en';
    const url = `https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=${tl}&dt=t&q=${encodeURIComponent(text)}`;
    
    const res = await fetch(url);
    if (res.ok) {
      const json = await res.json();
      if (json && json[0]) {
        return json[0].map((part: any) => part[0] || '').join('');
      }
    }
  } catch (e) {
    console.error('Translation fallback failed:', e);
  }
  
  return text;
}
