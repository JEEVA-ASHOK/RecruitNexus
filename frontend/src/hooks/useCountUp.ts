import { useEffect, useRef, useState } from 'react';

export function useCountUp(target: number, durationMs = 550): number {
  const safeTarget = Number.isFinite(target) ? Math.max(0, target) : 0;
  const [displayValue, setDisplayValue] = useState<number>(0);
  const currentRef = useRef<number>(0);

  useEffect(() => {
    if (
      typeof window !== 'undefined' &&
      window.matchMedia &&
      window.matchMedia('(prefers-reduced-motion: reduce)').matches
    ) {
      currentRef.current = safeTarget;
      setDisplayValue(safeTarget);
      return;
    }

    const startValue = currentRef.current;
    if (startValue === safeTarget) {
      setDisplayValue(safeTarget);
      return;
    }

    let frameId = 0;
    let startTime: number | null = null;

    const tick = (now: number) => {
      if (startTime === null) startTime = now;
      const elapsed = now - startTime;
      const progress = Math.min(1, elapsed / durationMs);
      // Cubic ease-out for smooth settling
      const eased = 1 - Math.pow(1 - progress, 3);
      const nextVal = Math.round(startValue + (safeTarget - startValue) * eased);

      currentRef.current = nextVal;
      setDisplayValue(nextVal);
      if (progress < 1) {
        frameId = window.requestAnimationFrame(tick);
      }
    };

    frameId = window.requestAnimationFrame(tick);
    return () => {
      if (frameId) window.cancelAnimationFrame(frameId);
    };
  }, [safeTarget, durationMs]);

  return displayValue;
}
