import React from 'react';

interface CompanyLogoProps {
  name?: string;
  logoUrl?: string;
  size?: number;
  className?: string;
  style?: React.CSSProperties;
  fallbackColor?: string;
}

const BRAND_COLORS: Record<string, { bg: string; text: string }> = {
  google: { bg: '#FFFFFF', text: '#4285F4' },
  microsoft: { bg: '#FFFFFF', text: '#00A4EF' },
  amazon: { bg: '#232F3E', text: '#FF9900' },
  zoho: { bg: '#FFFFFF', text: '#00A859' },
  flipkart: { bg: '#2874F0', text: '#FFE11B' },
  tcs: { bg: '#1B365D', text: '#FFFFFF' },
  wipro: { bg: '#FFFFFF', text: '#8B5CF6' },
  infosys: { bg: '#007CC3', text: '#FFFFFF' },
  cognizant: { bg: '#0033A0', text: '#FFFFFF' },
  hcltech: { bg: '#005FA9', text: '#FFFFFF' },
  hcl: { bg: '#005FA9', text: '#FFFFFF' },
  apple: { bg: '#000000', text: '#FFFFFF' },
  meta: { bg: '#0081FB', text: '#FFFFFF' },
  netflix: { bg: '#141414', text: '#E50914' },
  adobe: { bg: '#FF0000', text: '#FFFFFF' }
};

export const CompanyLogo: React.FC<CompanyLogoProps> = ({
  name = '',
  size = 40,
  className = '',
  style = {},
  fallbackColor
}) => {
  const normalizedName = name.trim().toLowerCase();

  const brandInfo = BRAND_COLORS[normalizedName] || {
    bg: fallbackColor ? `${fallbackColor}15` : '#EFF6FF',
    text: fallbackColor || '#2563EB'
  };

  const renderLogoContent = () => {
    // 1. GOOGLE
    if (normalizedName.includes('google')) {
      return (
        <svg width={size * 0.65} height={size * 0.65} viewBox="0 0 24 24">
          <path d="M22.56 12.25c0-.78-.07-1.53-.2-2.25H12v4.26h5.92c-.26 1.37-1.04 2.53-2.21 3.31v2.77h3.57c2.08-1.92 3.28-4.74 3.28-8.09z" fill="#4285F4"/>
          <path d="M12 23c2.97 0 5.46-.98 7.28-2.66l-3.57-2.77c-.98.66-2.23 1.06-3.71 1.06-2.86 0-5.29-1.93-6.16-4.53H2.18v2.84C3.99 20.53 7.7 23 12 23z" fill="#34A853"/>
          <path d="M5.84 14.09c-.22-.66-.35-1.36-.35-2.09s.13-1.43.35-2.09V7.06H2.18C1.43 8.55 1 10.22 1 12s.43 3.45 1.18 4.94l2.85-2.22.81-.63z" fill="#FBBC05"/>
          <path d="M12 5.38c1.62 0 3.06.56 4.21 1.64l3.15-3.15C17.45 2.09 14.97 1 12 1 7.7 1 3.99 3.47 2.18 7.06l3.66 2.84c.87-2.6 3.3-4.52 6.16-4.52z" fill="#EA4335"/>
        </svg>
      );
    }

    // 2. MICROSOFT
    if (normalizedName.includes('microsoft')) {
      return (
        <svg width={size * 0.6} height={size * 0.6} viewBox="0 0 23 23">
          <path fill="#F35325" d="M1 1h10v10H1z"/>
          <path fill="#81BC06" d="M12 1h10v10H12z"/>
          <path fill="#05A6F0" d="M1 12h10v10H1z"/>
          <path fill="#FFBA08" d="M12 12h10v10H12z"/>
        </svg>
      );
    }

    // 3. AMAZON
    if (normalizedName.includes('amazon')) {
      return (
        <svg width={size * 0.75} height={size * 0.55} viewBox="0 0 100 60">
          <text x="50" y="32" fill="#FFFFFF" fontSize="30" fontWeight="900" textAnchor="middle" fontFamily="sans-serif">amazon</text>
          <path d="M18 40 Q 50 55 82 40 M 76 36 L 84 40 L 78 46" fill="none" stroke="#FF9900" strokeWidth="5" strokeLinecap="round"/>
        </svg>
      );
    }

    // 4. ZOHO
    if (normalizedName.includes('zoho')) {
      return (
        <svg width={size * 0.75} height={size * 0.75} viewBox="0 0 100 100">
          <rect x="5" y="15" width="40" height="40" rx="8" fill="#E42528"/>
          <rect x="55" y="15" width="40" height="40" rx="8" fill="#249646"/>
          <rect x="5" y="55" width="40" height="40" rx="8" fill="#1B75BC"/>
          <rect x="55" y="55" width="40" height="40" rx="8" fill="#F4A21D"/>
          <text x="25" y="44" fill="#FFF" fontSize="26" fontWeight="bold" textAnchor="middle">Z</text>
          <text x="75" y="44" fill="#FFF" fontSize="26" fontWeight="bold" textAnchor="middle">O</text>
          <text x="25" y="84" fill="#FFF" fontSize="26" fontWeight="bold" textAnchor="middle">H</text>
          <text x="75" y="84" fill="#FFF" fontSize="26" fontWeight="bold" textAnchor="middle">O</text>
        </svg>
      );
    }

    // 5. FLIPKART
    if (normalizedName.includes('flipkart')) {
      return (
        <svg width={size * 0.7} height={size * 0.7} viewBox="0 0 100 100">
          <rect width="100" height="100" rx="20" fill="#2874F0"/>
          <path d="M30 25h40v50H30z" fill="#FFE11B" opacity="0.9"/>
          <text x="50" y="65" fill="#2874F0" fontSize="48" fontWeight="900" textAnchor="middle">f</text>
        </svg>
      );
    }

    // 6. TCS (TATA CONSULTANCY SERVICES)
    if (normalizedName.includes('tcs') || normalizedName.includes('tata')) {
      return (
        <svg width={size * 0.8} height={size * 0.5} viewBox="0 0 100 50">
          <rect width="100" height="50" rx="8" fill="#1B365D"/>
          <text x="50" y="35" fill="#FFFFFF" fontSize="26" fontWeight="900" letterSpacing="2" textAnchor="middle">TCS</text>
        </svg>
      );
    }

    // 7. WIPRO
    if (normalizedName.includes('wipro')) {
      return (
        <svg width={size * 0.75} height={size * 0.75} viewBox="0 0 100 100">
          <circle cx="50" cy="50" r="45" fill="#FFFFFF"/>
          <circle cx="35" cy="35" r="14" fill="#8B5CF6"/>
          <circle cx="65" cy="35" r="14" fill="#EC4899"/>
          <circle cx="50" cy="65" r="16" fill="#3B82F6"/>
          <text x="50" y="56" fill="#1E293B" fontSize="18" fontWeight="900" textAnchor="middle">wipro</text>
        </svg>
      );
    }

    // 8. INFOSYS
    if (normalizedName.includes('infosys')) {
      return (
        <svg width={size * 0.8} height={size * 0.5} viewBox="0 0 120 50">
          <rect width="120" height="50" rx="10" fill="#007CC3"/>
          <text x="60" y="34" fill="#FFFFFF" fontSize="22" fontWeight="900" letterSpacing="1" textAnchor="middle">Infosys</text>
        </svg>
      );
    }

    // 9. COGNIZANT
    if (normalizedName.includes('cognizant')) {
      return (
        <svg width={size * 0.8} height={size * 0.5} viewBox="0 0 130 50">
          <rect width="130" height="50" rx="10" fill="#0033A0"/>
          <text x="65" y="34" fill="#FFFFFF" fontSize="20" fontWeight="900" letterSpacing="0.5" textAnchor="middle">Cognizant</text>
        </svg>
      );
    }

    // 10. HCL / HCLTECH
    if (normalizedName.includes('hcl')) {
      return (
        <svg width={size * 0.8} height={size * 0.5} viewBox="0 0 110 50">
          <rect width="110" height="50" rx="10" fill="#005FA9"/>
          <text x="55" y="34" fill="#FFFFFF" fontSize="22" fontWeight="900" letterSpacing="1.5" textAnchor="middle">HCLTech</text>
        </svg>
      );
    }

    // 11. APPLE
    if (normalizedName.includes('apple')) {
      return (
        <svg width={size * 0.6} height={size * 0.6} viewBox="0 0 170 170" fill="#FFFFFF">
          <path d="M150.37 130.25c-2.45 5.66-5.35 10.87-8.71 15.66-4.58 6.53-8.33 11.05-11.22 13.56-4.48 4.12-9.28 6.23-14.42 6.35-3.69 0-8.14-1.05-13.32-3.18-5.19-2.12-9.97-3.17-14.34-3.17-4.58 0-9.49 1.05-14.75 3.17-5.26 2.13-9.5 3.24-12.74 3.35-4.34.13-9.16-1.9-14.48-6.1-3.23-2.63-7.14-7.25-11.74-13.86-7.83-11.22-13.86-23.79-18.08-37.71-4.22-13.92-6.33-27.13-6.33-39.63 0-14.68 3.57-26.79 10.72-36.33 7.15-9.54 16.34-14.39 27.58-14.54 4.58 0 9.77 1.22 15.57 3.66 5.8 2.44 9.87 3.66 12.21 3.66 2.01 0 6.13-1.28 12.36-3.84 6.23-2.56 11.45-3.72 15.66-3.48 11.64.67 21.05 4.88 28.23 12.63-10.37 6.28-15.42 15.17-15.15 26.68.27 10.04 4.17 18.25 11.7 24.63 4.2 3.55 8.94 6.1 14.22 7.65-2.77 8.24-6.49 16.27-11.16 24.09zM119.22 31.81c0-7.3 2.6-14.2 7.8-20.7 5.2-6.5 11.83-10.37 19.89-11.61.13 1.07.2 1.95.2 2.63 0 7.33-2.68 14.48-8.04 21.45-5.36 6.97-12.02 10.87-19.98 11.7-.13-.94-.2-1.92-.2-2.93z"/>
        </svg>
      );
    }

    // 12. META
    if (normalizedName.includes('meta')) {
      return (
        <svg width={size * 0.7} height={size * 0.5} viewBox="0 0 100 50">
          <rect width="100" height="50" rx="10" fill="#0081FB"/>
          <text x="50" y="34" fill="#FFFFFF" fontSize="22" fontWeight="900" textAnchor="middle">Meta</text>
        </svg>
      );
    }

    // DEFAULT FALLBACK: Dynamic initials styled badge
    const initials = name
      ? name.split(' ').map(w => w[0]).join('').substring(0, 2).toUpperCase()
      : 'C';

    return (
      <span style={{
        fontSize: `${Math.max(12, size * 0.42)}px`,
        fontWeight: 900,
        color: brandInfo.text,
        letterSpacing: '0.5px'
      }}>
        {initials}
      </span>
    );
  };

  const containerStyle: React.CSSProperties = {
    width: `${size}px`,
    height: `${size}px`,
    borderRadius: size > 48 ? '14px' : '10px',
    backgroundColor: brandInfo.bg,
    border: '1px solid #E2E8F0',
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
    overflow: 'hidden',
    flexShrink: 0,
    boxShadow: '0 2px 8px rgba(0, 0, 0, 0.04)',
    padding: '4px',
    ...style
  };

  return (
    <div style={containerStyle} className={`company-logo-badge ${className}`}>
      {renderLogoContent()}
    </div>
  );
};
