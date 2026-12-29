import React, { useEffect, useState } from 'react';
import { Hourglass } from 'lucide-react';

interface LoadingSpinnerProps {
  size?: 'sm' | 'md' | 'lg';
  fullPage?: boolean;
  label?: string;
  progress?: number;
}

export const LoadingSpinner: React.FC<LoadingSpinnerProps> = ({
  size,
  fullPage = false,
  label = 'RecruitNexus',
  progress
}) => {
  const effectiveSize = size ?? (fullPage ? 'lg' : 'md');
  const [autoProgress, setAutoProgress] = useState(14);

  useEffect(() => {
    if (typeof progress === 'number') return;

    setAutoProgress(14);
    const timer = window.setInterval(() => {
      setAutoProgress(prev => {
        if (prev >= 94) return 94;
        const step = prev < 50 ? 7 : prev < 80 ? 4 : 1;
        return Math.min(94, prev + step);
      });
    }, 85);

    return () => window.clearInterval(timer);
  }, [progress]);

  const displayProgress = Math.max(0, Math.min(100, Math.round(progress ?? autoProgress)));

  const config = {
    sm: { box: 84, stroke: 7, radius: 34, icon: 13, pctFont: '0.88rem', subFont: '0.62rem', labelFont: '0.82rem', gap: '8px' },
    md: { box: 118, stroke: 9, radius: 48, icon: 16, pctFont: '1.15rem', subFont: '0.75rem', labelFont: '0.98rem', gap: '12px' },
    lg: { box: 148, stroke: 11, radius: 60, icon: 20, pctFont: '1.45rem', subFont: '0.88rem', labelFont: '1.15rem', gap: '14px' }
  }[effectiveSize];

  const center = config.box / 2;
  const circumference = 2 * Math.PI * config.radius;
  const dashOffset = circumference * (1 - displayProgress / 100);

  const containerStyle: React.CSSProperties = fullPage
    ? {
        position: 'fixed',
        inset: 0,
        backgroundColor: 'rgba(255, 255, 255, 0.94)',
        display: 'flex',
        justifyContent: 'center',
        alignItems: 'center',
        zIndex: 9999,
        backdropFilter: 'blur(8px)',
      }
    : {
        display: 'flex',
        justifyContent: 'center',
        alignItems: 'center',
        padding: '24px',
        width: '100%'
      };

  return (
    <div style={containerStyle} role="status" aria-live="polite" aria-label={`${label} Loading ${displayProgress}%`}>
      <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: config.gap }}>
        <div
          style={{
            position: 'relative',
            width: config.box,
            height: config.box,
            borderRadius: '50%',
            boxShadow: '0 8px 28px rgba(43, 75, 242, 0.14)',
            background: 'radial-gradient(circle, rgba(220, 227, 253, 0.35) 0%, rgba(255, 255, 255, 0) 70%)',
          }}
        >
          <svg
            width={config.box}
            height={config.box}
            viewBox={`0 0 ${config.box} ${config.box}`}
            style={{ display: 'block', transform: 'rotate(-90deg)' }}
          >
            <circle
              cx={center}
              cy={center}
              r={config.radius}
              fill="none"
              stroke="#DCE3FD"
              strokeWidth={config.stroke}
            />
            <circle
              cx={center}
              cy={center}
              r={config.radius}
              fill="none"
              stroke="#2B4BF2"
              strokeWidth={config.stroke}
              strokeLinecap="round"
              strokeDasharray={circumference}
              strokeDashoffset={dashOffset}
              style={{ transition: 'stroke-dashoffset 0.14s ease-out' }}
            />
          </svg>

          <div
            style={{
              position: 'absolute',
              inset: 0,
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              justifyContent: 'center',
              gap: '2px',
              pointerEvents: 'none',
            }}
          >
            <div style={{ display: 'flex', alignItems: 'center', gap: '4px' }}>
              <Hourglass className="hourglass-flip" size={config.icon} color="#2B4BF2" strokeWidth={2.2} />
              <span
                style={{
                  color: '#2B4BF2',
                  fontSize: config.pctFont,
                  fontWeight: 700,
                  lineHeight: 1,
                  fontVariantNumeric: 'tabular-nums',
                }}
              >
                {displayProgress}
                <span style={{ fontSize: '0.68em', fontWeight: 600 }}>%</span>
              </span>
            </div>
            <span
              style={{
                color: '#2B4BF2',
                fontSize: config.subFont,
                fontWeight: 600,
                lineHeight: 1.2,
              }}
            >
              Loading...
            </span>
          </div>
        </div>

        <span
          style={{
            color: '#111827',
            fontSize: config.labelFont,
            fontWeight: 600,
            letterSpacing: '-0.01em',
          }}
        >
          {label}
        </span>
      </div>
    </div>
  );
};
