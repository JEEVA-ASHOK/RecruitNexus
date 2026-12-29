import React, { Suspense, lazy, useEffect, useState } from 'react';
import { BrowserRouter as Router, Routes, Route, Navigate, useLocation } from 'react-router-dom';
import { LanguageProvider } from './context/LanguageContext';
import { LoadingSpinner } from './components/LoadingSpinner';
import { NavBar } from './components/NavBar';
import { LandingPage } from './pages/LandingPage';
import { Login } from './pages/Login';
import { Register } from './pages/Register';
import { FloatingAiAssistant } from './components/FloatingAiAssistant';
import { AutoLogoutManager } from './components/AutoLogoutManager';
import { WelcomeCelebrationBanner } from './components/WelcomeCelebrationBanner';

const JobListings = lazy(() => import('./pages/JobListings').then(m => ({ default: m.JobListings })));
const CandidateDashboard = lazy(() => import('./pages/CandidateDashboard').then(m => ({ default: m.CandidateDashboard })));
const RecruiterDashboard = lazy(() => import('./pages/RecruiterDashboard').then(m => ({ default: m.RecruiterDashboard })));
const Companies = lazy(() => import('./pages/Companies').then(m => ({ default: m.Companies })));
const AiTools = lazy(() => import('./pages/AiTools').then(m => ({ default: m.AiTools })));
const Resources = lazy(() => import('./pages/Resources').then(m => ({ default: m.Resources })));
const Pricing = lazy(() => import('./pages/Pricing').then(m => ({ default: m.Pricing })));
const AnalyticsDashboard = lazy(() => import('./pages/AnalyticsDashboard').then(m => ({ default: m.AnalyticsDashboard })));
const ForgotPassword = lazy(() => import('./pages/ForgotPassword').then(m => ({ default: m.ForgotPassword })));
const ResetPassword = lazy(() => import('./pages/ResetPassword').then(m => ({ default: m.ResetPassword })));
const CompanyProfile = lazy(() => import('./pages/CompanyProfile').then(m => ({ default: m.CompanyProfile })));
const SavedJobs = lazy(() => import('./pages/SavedJobs').then(m => ({ default: m.SavedJobs })));
const Employers = lazy(() => import('./pages/Employers').then(m => ({ default: m.Employers })));
const AccountSettings = lazy(() => import('./pages/AccountSettings').then(m => ({ default: m.AccountSettings })));

// Protected Route Component
const ProtectedRoute: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const token = localStorage.getItem('token');
  if (!token) {
    return <Navigate to="/login" replace />;
  }
  return <>{children}</>;
};

// Dashboard Route Dispatcher
const DashboardDispatcher: React.FC = () => {
  const userJson = localStorage.getItem('user');
  if (!userJson) return <Navigate to="/login" replace />;
  
  const user = JSON.parse(userJson);
  if (user.role === 'Recruiter' || user.role === 'Admin') {
    return <RecruiterDashboard />;
  }
  return <CandidateDashboard />;
};

// Unified page transition loader shown whenever any route loads
const RouteChangeLoader: React.FC = () => {
  const location = useLocation();
  const [visible, setVisible] = useState(true);
  const [progress, setProgress] = useState(18);

  useEffect(() => {
    setVisible(true);
    setProgress(22);

    const t1 = window.setTimeout(() => setProgress(54), 90);
    const t2 = window.setTimeout(() => setProgress(86), 210);
    const t3 = window.setTimeout(() => setProgress(100), 340);
    const hideTimer = window.setTimeout(() => setVisible(false), 460);

    return () => {
      window.clearTimeout(t1);
      window.clearTimeout(t2);
      window.clearTimeout(t3);
      window.clearTimeout(hideTimer);
    };
  }, [location.pathname]);

  if (!visible) return null;
  return <LoadingSpinner fullPage progress={progress} />;
};

function App() {
  return (
    <LanguageProvider>
      <Router>
        <RouteChangeLoader />
        <div style={{ minHeight: '100vh', display: 'flex', flexDirection: 'column', position: 'relative', overflowX: 'hidden' }}>
        <NavBar />
        <main style={{ flex: 1, position: 'relative', zIndex: 1 }}>
          <Suspense fallback={<LoadingSpinner fullPage />}>
          <Routes>
            <Route path="/" element={<LandingPage />} />
            <Route path="/jobs" element={<JobListings />} />
            <Route path="/login" element={<Login />} />
            <Route path="/register" element={<Register />} />
            <Route path="/forgot-password" element={<ForgotPassword />} />
            <Route path="/reset-password" element={<ResetPassword />} />
            <Route 
              path="/dashboard" 
              element={
                <ProtectedRoute>
                  <DashboardDispatcher />
                </ProtectedRoute>
              } 
            />
            <Route 
              path="/analytics" 
              element={
                <ProtectedRoute>
                  <AnalyticsDashboard />
                </ProtectedRoute>
              } 
            />
            <Route 
              path="/settings" 
              element={
                <ProtectedRoute>
                  <AccountSettings />
                </ProtectedRoute>
              } 
            />
            <Route 
              path="/saved-jobs" 
              element={
                <ProtectedRoute>
                  <SavedJobs />
                </ProtectedRoute>
              } 
            />
            <Route path="/companies" element={<Companies />} />
            <Route path="/company/:id" element={<CompanyProfile />} />
            <Route path="/ai-tools" element={<AiTools />} />
            <Route path="/resources" element={<Resources />} />
            <Route path="/pricing" element={<Pricing />} />
            <Route path="/employers" element={<Employers />} />
            {/* Fallback to Job Listings */}
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
          </Suspense>
        </main>
        <footer style={styles.footer}>
          <p>© {new Date().getFullYear()} RecruitNexus - AI Recruitment Portal. All rights reserved.</p>
        </footer>
        <WelcomeCelebrationBanner />
        <FloatingAiAssistant />
        <AutoLogoutManager />
      </div>
    </Router>
    </LanguageProvider>
  );
}

const styles = {
  footer: {
    textAlign: 'center' as const,
    padding: '30px',
    color: '#6B7280',
    fontSize: '0.85rem',
    borderTop: '1px solid var(--glass-border)',
    marginTop: '60px',
  }
};

export default App;
