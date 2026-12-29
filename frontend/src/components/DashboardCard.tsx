import React from 'react';
import { useCountUp } from '../hooks/useCountUp';

interface DashboardCardProps {
  title: string;
  value: string | number;
  subtext?: string;
  icon: React.ReactNode;
  accentColor?: string;
}

function parseAnimatedMetric(raw: string | number): { isNumeric: boolean; target: number; suffix: string } {
  if (typeof raw === 'number' && Number.isFinite(raw)) {
    return { isNumeric: true, target: raw, suffix: '' };
  }
  if (typeof raw === 'string') {
    const match = raw.trim().match(/^(\d+)([%+]?)$/);
    if (match) {
      return { isNumeric: true, target: parseInt(match[1], 10), suffix: match[2] || '' };
    }
  }
  return { isNumeric: false, target: 0, suffix: '' };
}

export const DashboardCard: React.FC<DashboardCardProps> = ({
  title,
  value,
  subtext,
  icon,
  accentColor = '#2563EB'
}) => {
  const parsed = parseAnimatedMetric(value);
  const animatedNumber = useCountUp(parsed.isNumeric ? parsed.target : 0);
  const renderedValue = parsed.isNumeric ? `${animatedNumber}${parsed.suffix}` : value;

  return (
    <div className="glass-panel interactive-card" style={styles.card}>
      <div style={styles.header}>
        <span style={styles.title}>{title}</span>
        <div className="card-icon-badge" style={{ ...styles.iconContainer, color: accentColor, backgroundColor: `${accentColor}15`, border: `1px solid ${accentColor}30` }}>
          {icon}
        </div>
      </div>
      <div style={styles.value}>{renderedValue}</div>
      {subtext && <div style={styles.subtext}>{subtext}</div>}
    </div>
  );
};

const styles = {
  card: {
    padding: '20px',
    background: '#FFFFFF',
    border: '1px solid #E5E7EB',
    borderRadius: '16px',
    display: 'flex',
    flexDirection: 'column' as const,
    gap: '12px',
    flex: 1,
    minWidth: '220px',
  },
  header: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'flex-start',
  },
  title: {
    fontSize: '0.82rem',
    fontWeight: 700,
    color: '#4B5563',
    textTransform: 'uppercase' as const,
    letterSpacing: '0.5px',
  },
  iconContainer: {
    padding: '8px',
    borderRadius: '10px',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  value: {
    fontSize: '1.8rem',
    fontWeight: 800,
    color: '#111827',
    lineHeight: '1.1',
    fontVariantNumeric: 'tabular-nums',
  },
  subtext: {
    fontSize: '0.78rem',
    color: '#6B7280',
    fontWeight: 500,
  },
};
