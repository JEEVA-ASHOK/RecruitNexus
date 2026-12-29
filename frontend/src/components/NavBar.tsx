import React, { useState, useEffect, useRef } from 'react';
import { Link, useNavigate, useLocation } from 'react-router-dom';
import { Briefcase, User as UserIcon, LogOut, LayoutDashboard, Globe, Clock, ChevronDown, Settings, Check, UserCheck, FileText, Bookmark, Menu, X } from 'lucide-react';
import { t } from '../i18n';
import { useLanguage } from '../context/LanguageContext';
import { apiRequest, fetchOwnProfilePhotoBlob, clearOwnProfilePhotoCache } from '../api';
import { NotificationCenter } from './NotificationCenter';
import { getStoredProfileCompletion } from '../utils/profileCompletion';

export const NavBar: React.FC = () => {
  const navigate = useNavigate();
  const location = useLocation();
  const { language } = useLanguage();
  const userJson = localStorage.getItem('user');
  const user = userJson ? JSON.parse(userJson) : null;
  const [lang, setLang] = useState(localStorage.getItem('portalLang') || 'English');
  const [currentTime, setCurrentTime] = useState(new Date());

  const [navApplications, setNavApplications] = useState<any[]>([]);
  const [navInterviews, setNavInterviews] = useState<any[]>([]);
  const [showProfileMenu, setShowProfileMenu] = useState(false);
  const [showLangSubmenu, setShowLangSubmenu] = useState(false);
  const [showMobileLangSubmenu, setShowMobileLangSubmenu] = useState(false);
  const [isMobileMenuOpen, setIsMobileMenuOpen] = useState(false);
  const [isMobileViewport, setIsMobileViewport] = useState(() =>
    typeof window !== 'undefined' ? window.matchMedia('(max-width: 768px)').matches : false
  );
  const [userPhoto, setUserPhoto] = useState<string | null>(null);

  const menuRef = useRef<HTMLDivElement>(null);
  const burgerBtnRef = useRef<HTMLButtonElement>(null);
  const drawerCloseBtnRef = useRef<HTMLButtonElement>(null);
  const userPhotoUrlRef = useRef<string | null>(null);

  const revokeUserPhotoUrl = () => {
    if (userPhotoUrlRef.current) {
      URL.revokeObjectURL(userPhotoUrlRef.current);
      userPhotoUrlRef.current = null;
    }
  };

  const languagesList = [
    { name: 'English', label: 'English' },
    { name: 'Tamil', label: 'Tamil (தமிழ்)' },
    { name: 'Hindi', label: 'Hindi (हिन्दी)' },
    { name: 'Kannada', label: 'Kannada (ಕನ್ನಡ)' },
    { name: 'Malayalam', label: 'Malayalam (മലയാളം)' },
    { name: 'Japanese', label: 'Japanese (日本語)' }
  ];

  const [completionPct, setCompletionPct] = useState(75);

  useEffect(() => {
    const calcScore = () => {
      const details = getStoredProfileCompletion();
      setCompletionPct(details.percentage);
    };

    calcScore();
    window.addEventListener('personal-info-updated', calcScore);
    window.addEventListener('profile-photo-updated', calcScore);
    return () => {
      window.removeEventListener('personal-info-updated', calcScore);
      window.removeEventListener('profile-photo-updated', calcScore);
    };
  }, [userJson]);

  const reloadNavData = () => {
    if (user) {
      apiRequest('/applications').then(({ data }) => {
        if (data) {
          const list = Array.isArray(data) ? data : (data.items || []);
          setNavApplications(list);
        }
      });
      apiRequest('/interviews').then(({ data }) => {
        if (data) {
          const list = Array.isArray(data) ? data : (data.items || []);
          setNavInterviews(list);
        }
      });
    }
  };

  useEffect(() => {
    reloadNavData();
  }, [userJson]);

  useEffect(() => {
    const handleActionCompleted = () => {
      reloadNavData();
    };
    window.addEventListener('interview-action-completed', handleActionCompleted);
    return () => window.removeEventListener('interview-action-completed', handleActionCompleted);
  }, [userJson]);

  useEffect(() => {
    let active = true;
    const uObj = userJson ? JSON.parse(userJson) : null;
    const uId = uObj?.id || uObj?.userId;

    // Purge any legacy localStorage base64 photo keys
    localStorage.removeItem('candidatePhoto');
    localStorage.removeItem('profilePhoto');
    localStorage.removeItem('avatar');
    if (uId) {
      localStorage.removeItem(`profilePhoto_${uId}`);
    }

    const loadPhoto = async () => {
      if (!uId) {
        revokeUserPhotoUrl();
        if (active) setUserPhoto(null);
        return;
      }

      const blob = await fetchOwnProfilePhotoBlob();
      if (!active) return;

      revokeUserPhotoUrl();
      if (blob) {
        const nextUrl = URL.createObjectURL(blob);
        userPhotoUrlRef.current = nextUrl;
        setUserPhoto(nextUrl);
      } else {
        setUserPhoto(null);
      }
    };

    loadPhoto();
    window.addEventListener('profile-photo-updated', loadPhoto);
    return () => {
      active = false;
      window.removeEventListener('profile-photo-updated', loadPhoto);
    };
  }, [userJson]);

  useEffect(() => {
    return () => {
      revokeUserPhotoUrl();
    };
  }, []);

  useEffect(() => {
    const timer = setInterval(() => {
      setCurrentTime(new Date());
    }, 1000);
    return () => clearInterval(timer);
  }, []);

  useEffect(() => {
    const handleClickOutside = (event: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(event.target as Node)) {
        setShowProfileMenu(false);
        setShowLangSubmenu(false);
      }
    };
    document.addEventListener('mousedown', handleClickOutside);
    return () => document.removeEventListener('mousedown', handleClickOutside);
  }, []);

  useEffect(() => {
    if (typeof window === 'undefined') return;
    const mediaQuery = window.matchMedia('(max-width: 768px)');
    const handleMediaChange = (e: MediaQueryListEvent) => {
      setIsMobileViewport(e.matches);
      if (!e.matches) {
        setIsMobileMenuOpen(false);
      }
    };
    setIsMobileViewport(mediaQuery.matches);
    mediaQuery.addEventListener('change', handleMediaChange);
    return () => mediaQuery.removeEventListener('change', handleMediaChange);
  }, []);

  // Automatically close mobile menu and dropdowns on route navigation
  useEffect(() => {
    setIsMobileMenuOpen(false);
    setShowProfileMenu(false);
    setShowLangSubmenu(false);
    setShowMobileLangSubmenu(false);
  }, [location.pathname, location.search]);

  // Escape key, focus management & scroll lock while mobile drawer is open
  useEffect(() => {
    if (!isMobileMenuOpen) return;

    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setIsMobileMenuOpen(false);
        burgerBtnRef.current?.focus();
      }
    };

    const previousBodyOverflowY = document.body.style.overflowY;
    document.body.style.overflowY = 'hidden';
    window.addEventListener('keydown', handleKeyDown);
    drawerCloseBtnRef.current?.focus();

    return () => {
      document.body.style.overflowY = previousBodyOverflowY;
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [isMobileMenuOpen]);

  const formatDateTime = (date: Date) => {
    const options: Intl.DateTimeFormatOptions = {
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
      hour12: true
    };
    return date.toLocaleString('en-US', options);
  };

  const handleLogout = () => {
    localStorage.removeItem('token');
    localStorage.removeItem('user');
    clearOwnProfilePhotoCache();
    revokeUserPhotoUrl();
    setUserPhoto(null);
    window.dispatchEvent(new Event('profile-photo-updated'));
    setShowProfileMenu(false);
    setIsMobileMenuOpen(false);
    navigate('/login');
  };

  const handleSelectLang = (selected: string) => {
    setLang(selected);
    localStorage.setItem('portalLang', selected);
    window.dispatchEvent(new Event('language-changed'));
    setShowLangSubmenu(false);
    setShowMobileLangSubmenu(false);
  };

  const isActive = (path: string) => {
    if (path === '/' && (location.pathname === '/' || location.pathname === '')) return true;
    return location.pathname === path;
  };

  return (
    <>
    <nav className="rn-navbar">
      <div className="rn-nav-container">
        {/* LOGO CONTAINER */}
        <Link to="/" className="rn-nav-logo">
          <div className="rn-nav-logo-badge">
            <Briefcase size={22} color="#FFFFFF" />
          </div>
          <span className="rn-nav-logo-text">
            Recruit<span style={{ color: '#2563EB', fontWeight: 800 }}>Nexus</span>
          </span>
        </Link>

        {/* DESKTOP NAVIGATION LINKS */}
        <div className="rn-nav-desktop-links">
          <Link 
            to="/" 
            className={`nav-item-link ${isActive('/') ? 'active-link' : ''}`}
          >
            {t('navbar.home')}
          </Link>
          
          <Link 
            to="/jobs" 
            className={`nav-item-link ${isActive('/jobs') ? 'active-link' : ''}`}
          >
            {t('navbar.jobs')}
          </Link>

          <Link 
            to="/companies" 
            className={`nav-item-link ${isActive('/companies') ? 'active-link' : ''}`}
          >
            {t('navbar.companies')}
          </Link>

          <Link 
            to="/ai-tools" 
            className={`nav-item-link ${isActive('/ai-tools') ? 'active-link' : ''}`}
          >
            {t('navbar.ai_tools')}
          </Link>

          <Link 
            to="/resources" 
            className={`nav-item-link ${isActive('/resources') ? 'active-link' : ''}`}
          >
            {t('navbar.resources')}
          </Link>

          <Link 
            to="/pricing" 
            className={`nav-item-link ${isActive('/pricing') ? 'active-link' : ''}`}
          >
            {t('navbar.pricing')}
          </Link>

          <Link 
            to="/employers" 
            className={`nav-employers-btn ${isActive('/employers') ? 'active-link' : ''}`}
          >
            {t('navbar.for_employers')}
          </Link>

          {/* USER PROFILE SECTION WITH INTEGRATED LANGUAGE SUBMENU */}
          {user ? (
            <div className="rn-nav-user-section" ref={menuRef}>
              {!isMobileViewport && (
                <NotificationCenter 
                  applications={navApplications} 
                  interviews={navInterviews} 
                  isRecruiter={user.role === 'Recruiter' || user.role === 'Admin'} 
                  onActionComplete={() => window.dispatchEvent(new Event('interview-action-completed'))}
                />
              )}

              <div style={{ position: 'relative' }}>
                <button 
                  onClick={() => {
                    setShowProfileMenu(!showProfileMenu);
                    setShowLangSubmenu(false);
                  }}
                  style={styles.profileBadgeBtn}
                >
                  {userPhoto ? (
                    <img src={userPhoto} alt="Profile" style={{ width: '22px', height: '22px', borderRadius: '50%', objectFit: 'cover' }} />
                  ) : (
                    <UserIcon size={14} color="#2563EB" />
                  )}
                  <span style={styles.profileName} title={user.fullName}>{user.fullName}</span>
                  <span className="badge badge-purple" style={{ fontSize: '0.65rem', padding: '2px 6px' }}>
                    {user.role}
                  </span>
                  <ChevronDown size={14} color="#6B7280" />
                </button>

                {/* PROFILE DROPDOWN CARD */}
                {showProfileMenu && (
                  <div style={styles.dropdownMenu}>
                    <div style={styles.menuHeader}>
                      <span style={{ fontWeight: 700, color: '#111827', fontSize: '0.9rem' }}>{user.fullName}</span>
                      <span style={{ fontSize: '0.78rem', color: '#6B7280' }}>{user.email}</span>
                      
                      {/* Profile Completion Bar */}
                      <div style={{ marginTop: '8px', paddingTop: '8px', borderTop: '1px solid #F1F5F9' }}>
                        <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '0.75rem', fontWeight: 600, color: '#2563EB', marginBottom: '4px' }}>
                          <span>{t('navbar.profile_pct', { pct: completionPct })}</span>
                        </div>
                        <div style={{ width: '100%', height: '6px', background: '#E2E8F0', borderRadius: '3px', overflow: 'hidden' }}>
                          <div style={{ width: `${completionPct}%`, height: '100%', background: '#2563EB', borderRadius: '3px', transition: 'width 0.3s ease' }} />
                        </div>
                      </div>
                    </div>
                    
                    <div style={styles.menuDivider} />

                    <div 
                      onClick={() => {
                        setShowProfileMenu(false);
                        if (location.pathname !== '/dashboard') navigate('/dashboard');
                        setTimeout(() => {
                          window.dispatchEvent(new Event('open-personal-info-modal'));
                        }, 100);
                      }}
                      style={styles.menuItem}
                    >
                      <UserCheck size={16} color="#2563EB" />
                      <span>{t('navbar.personal_info')}</span>
                    </div>

                    <Link 
                      to="/saved-jobs" 
                      onClick={() => setShowProfileMenu(false)}
                      style={styles.menuItem}
                    >
                      <Bookmark size={16} color="#2563EB" />
                      <span>{t('navbar.saved_jobs')}</span>
                    </Link>

                    <Link 
                      to="/dashboard" 
                      onClick={() => setShowProfileMenu(false)}
                      style={styles.menuItem}
                    >
                      <Briefcase size={16} color="#4B5563" />
                      <span>{t('navbar.professional_profile')}</span>
                    </Link>

                    <Link 
                      to="/dashboard" 
                      onClick={() => setShowProfileMenu(false)}
                      style={styles.menuItem}
                    >
                      <FileText size={16} color="#4B5563" />
                      <span>{t('navbar.resume_docs')}</span>
                    </Link>

                    <Link 
                      to="/settings" 
                      onClick={() => setShowProfileMenu(false)}
                      style={styles.menuItem}
                    >
                      <Settings size={16} color="#4B5563" />
                      <span>{t('navbar.account_settings')}</span>
                    </Link>

                    {/* LANGUAGE SUBMENU TRIGGER */}
                    <div 
                      onClick={() => setShowLangSubmenu(!showLangSubmenu)}
                      style={styles.menuItem}
                    >
                      <Globe size={16} color="#4B5563" />
                      <span>{t('navbar.language')} ({lang})</span>
                      <ChevronDown size={14} color="#6B7280" style={{ marginLeft: 'auto', transform: showLangSubmenu ? 'rotate(180deg)' : 'none' }} />
                    </div>

                    {/* LANGUAGE EXPANDABLE SUBMENU OPTIONS */}
                    {showLangSubmenu && (
                      <div style={styles.langSubmenuBox}>
                        {languagesList.map((l) => (
                          <button
                            key={l.name}
                            onClick={() => handleSelectLang(l.name)}
                            style={{
                              ...styles.langOptionBtn,
                              background: lang === l.name ? '#EFF6FF' : 'none',
                              color: lang === l.name ? '#2563EB' : '#374151',
                              fontWeight: lang === l.name ? 700 : 500,
                            }}
                          >
                            <span>{l.label}</span>
                            {lang === l.name && <Check size={14} color="#2563EB" />}
                          </button>
                        ))}
                      </div>
                    )}

                    <div style={styles.menuDivider} />

                    <button onClick={handleLogout} style={{ ...styles.menuItem, color: '#DC2626' }}>
                      <LogOut size={16} color="#DC2626" />
                      <span>{t('navbar.sign_out')}</span>
                    </button>
                  </div>
                )}
              </div>
            </div>
          ) : (
            <div className="rn-nav-auth-buttons" ref={menuRef}>
              {/* GUEST COMPACT LANGUAGE TRIGGER */}
              <div style={{ position: 'relative' }}>
                <button 
                  onClick={() => setShowLangSubmenu(!showLangSubmenu)}
                  style={styles.guestLangBtn}
                  title="Select Language"
                >
                  <Globe size={16} color="#4B5563" />
                  <span>{lang}</span>
                  <ChevronDown size={12} color="#6B7280" />
                </button>

                {showLangSubmenu && (
                  <div style={{ ...styles.dropdownMenu, right: 0, width: '180px' }}>
                    {languagesList.map((l) => (
                      <button
                        key={l.name}
                        onClick={() => handleSelectLang(l.name)}
                        style={{
                          ...styles.langOptionBtn,
                          background: lang === l.name ? '#EFF6FF' : 'none',
                          color: lang === l.name ? '#2563EB' : '#374151',
                          fontWeight: lang === l.name ? 700 : 500,
                        }}
                      >
                        <span>{l.label}</span>
                        {lang === l.name && <Check size={14} color="#2563EB" />}
                      </button>
                    ))}
                  </div>
                )}
              </div>

              <Link to="/login" style={styles.loginLink}>
                {t('sign_in')}
              </Link>
              <Link to="/register" className="btn-primary" style={styles.getStartedBtn}>
                Get Started
              </Link>
            </div>
          )}
        </div>

        {/* MOBILE TOP BAR ACTIONS (<= 768px) */}
        <div className="rn-nav-mobile-actions">
          {user && isMobileViewport && (
            <NotificationCenter
              applications={navApplications}
              interviews={navInterviews}
              isRecruiter={user.role === 'Recruiter' || user.role === 'Admin'}
              onActionComplete={() => window.dispatchEvent(new Event('interview-action-completed'))}
            />
          )}
          <button
            ref={burgerBtnRef}
            type="button"
            className="rn-nav-burger-btn"
            aria-label={isMobileMenuOpen ? 'Close navigation menu' : 'Open navigation menu'}
            aria-expanded={isMobileMenuOpen}
            aria-controls="rn-mobile-nav-drawer"
            onClick={() => {
              setIsMobileMenuOpen((prev) => !prev);
              setShowLangSubmenu(false);
              setShowMobileLangSubmenu(false);
            }}
          >
            {isMobileMenuOpen ? <X size={22} /> : <Menu size={22} />}
          </button>
        </div>
      </div>
    </nav>

    {/* MOBILE NAVIGATION DRAWER (z-index 900; strictly below application modals >= 999) */}
    {isMobileMenuOpen && (
      <>
        <div
          className="rn-mobile-backdrop"
          aria-hidden="true"
          onClick={() => setIsMobileMenuOpen(false)}
        />
        <aside
          id="rn-mobile-nav-drawer"
          role="dialog"
          aria-modal="true"
          aria-label="Mobile Navigation"
          className="rn-mobile-drawer"
        >
          <div className="rn-mobile-drawer-header">
            <Link
              to="/"
              className="rn-nav-logo"
              onClick={() => setIsMobileMenuOpen(false)}
            >
              <div className="rn-nav-logo-badge">
                <Briefcase size={20} color="#FFFFFF" />
              </div>
              <span className="rn-nav-logo-text" style={{ fontSize: '1.18rem' }}>
                Recruit<span style={{ color: '#2563EB', fontWeight: 800 }}>Nexus</span>
              </span>
            </Link>
            <button
              ref={drawerCloseBtnRef}
              type="button"
              className="rn-mobile-close-btn"
              aria-label="Close navigation menu"
              onClick={() => {
                setIsMobileMenuOpen(false);
                burgerBtnRef.current?.focus();
              }}
            >
              <X size={20} />
            </button>
          </div>

          <div className="rn-mobile-drawer-body">
            {user && (
              <div className="rn-mobile-user-card">
                <div style={{ display: 'flex', alignItems: 'center', gap: '10px', minWidth: 0 }}>
                  {userPhoto ? (
                    <img src={userPhoto} alt="Profile" style={{ width: '36px', height: '36px', borderRadius: '50%', objectFit: 'cover', flexShrink: 0 }} />
                  ) : (
                    <div style={{ width: '36px', height: '36px', borderRadius: '50%', background: '#EFF6FF', display: 'flex', alignItems: 'center', justifyContent: 'center', flexShrink: 0 }}>
                      <UserIcon size={18} color="#2563EB" />
                    </div>
                  )}
                  <div style={{ minWidth: 0, flex: 1 }}>
                    <div style={{ fontWeight: 700, color: '#111827', fontSize: '0.92rem', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                      {user.fullName}
                    </div>
                    <div style={{ fontSize: '0.78rem', color: '#6B7280', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                      {user.email}
                    </div>
                  </div>
                  <span className="badge badge-purple" style={{ fontSize: '0.68rem', padding: '2px 8px', flexShrink: 0 }}>
                    {user.role}
                  </span>
                </div>
                <div style={{ paddingTop: '6px', borderTop: '1px solid #E5E7EB' }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '0.75rem', fontWeight: 600, color: '#2563EB', marginBottom: '4px' }}>
                    <span>{t('navbar.profile_pct', { pct: completionPct })}</span>
                  </div>
                  <div style={{ width: '100%', height: '6px', background: '#E2E8F0', borderRadius: '3px', overflow: 'hidden' }}>
                    <div style={{ width: `${completionPct}%`, height: '100%', background: '#2563EB', borderRadius: '3px', transition: 'width 0.3s ease' }} />
                  </div>
                </div>
              </div>
            )}

            <Link
              to="/"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/') ? 'active-link' : ''}`}
            >
              {t('navbar.home')}
            </Link>
            <Link
              to="/jobs"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/jobs') ? 'active-link' : ''}`}
            >
              {t('navbar.jobs')}
            </Link>
            <Link
              to="/companies"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/companies') ? 'active-link' : ''}`}
            >
              {t('navbar.companies')}
            </Link>
            <Link
              to="/ai-tools"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/ai-tools') ? 'active-link' : ''}`}
            >
              {t('navbar.ai_tools')}
            </Link>
            <Link
              to="/resources"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/resources') ? 'active-link' : ''}`}
            >
              {t('navbar.resources')}
            </Link>
            <Link
              to="/pricing"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link ${isActive('/pricing') ? 'active-link' : ''}`}
            >
              {t('navbar.pricing')}
            </Link>
            <Link
              to="/employers"
              onClick={() => setIsMobileMenuOpen(false)}
              className={`rn-mobile-nav-link employers-cta ${isActive('/employers') ? 'active-link' : ''}`}
            >
              {t('navbar.for_employers')}
            </Link>

            <div className="rn-mobile-section-divider" />

            {user ? (
              <>
                <button
                  type="button"
                  onClick={() => {
                    setIsMobileMenuOpen(false);
                    if (location.pathname !== '/dashboard') navigate('/dashboard');
                    setTimeout(() => {
                      window.dispatchEvent(new Event('open-personal-info-modal'));
                    }, 100);
                  }}
                  className="rn-mobile-action-btn"
                >
                  <UserCheck size={17} color="#2563EB" />
                  <span>{t('navbar.personal_info')}</span>
                </button>

                <Link
                  to="/saved-jobs"
                  onClick={() => setIsMobileMenuOpen(false)}
                  className="rn-mobile-action-btn"
                >
                  <Bookmark size={17} color="#2563EB" />
                  <span>{t('navbar.saved_jobs')}</span>
                </Link>

                <Link
                  to="/dashboard"
                  onClick={() => setIsMobileMenuOpen(false)}
                  className="rn-mobile-action-btn"
                >
                  <Briefcase size={17} color="#4B5563" />
                  <span>{t('navbar.professional_profile')}</span>
                </Link>

                <Link
                  to="/dashboard"
                  onClick={() => setIsMobileMenuOpen(false)}
                  className="rn-mobile-action-btn"
                >
                  <FileText size={17} color="#4B5563" />
                  <span>{t('navbar.resume_docs')}</span>
                </Link>

                <Link
                  to="/settings"
                  onClick={() => setIsMobileMenuOpen(false)}
                  className="rn-mobile-action-btn"
                >
                  <Settings size={17} color="#4B5563" />
                  <span>{t('navbar.account_settings')}</span>
                </Link>

                <button
                  type="button"
                  onClick={() => setShowMobileLangSubmenu((prev) => !prev)}
                  className="rn-mobile-action-btn"
                >
                  <Globe size={17} color="#4B5563" />
                  <span>{t('navbar.language')} ({lang})</span>
                  <ChevronDown size={15} color="#6B7280" style={{ marginLeft: 'auto', transform: showMobileLangSubmenu ? 'rotate(180deg)' : 'none' }} />
                </button>

                {showMobileLangSubmenu && (
                  <div style={styles.langSubmenuBox}>
                    {languagesList.map((l) => (
                      <button
                        key={l.name}
                        type="button"
                        onClick={() => handleSelectLang(l.name)}
                        style={{
                          ...styles.langOptionBtn,
                          background: lang === l.name ? '#EFF6FF' : 'none',
                          color: lang === l.name ? '#2563EB' : '#374151',
                          fontWeight: lang === l.name ? 700 : 500,
                        }}
                      >
                        <span>{l.label}</span>
                        {lang === l.name && <Check size={14} color="#2563EB" />}
                      </button>
                    ))}
                  </div>
                )}

                <div className="rn-mobile-section-divider" />

                <button
                  type="button"
                  onClick={handleLogout}
                  className="rn-mobile-action-btn"
                  style={{ color: '#DC2626', fontWeight: 600 }}
                >
                  <LogOut size={17} color="#DC2626" />
                  <span>{t('navbar.sign_out')}</span>
                </button>
              </>
            ) : (
              <>
                <button
                  type="button"
                  onClick={() => setShowMobileLangSubmenu((prev) => !prev)}
                  className="rn-mobile-action-btn"
                >
                  <Globe size={17} color="#4B5563" />
                  <span>{t('navbar.language')} ({lang})</span>
                  <ChevronDown size={15} color="#6B7280" style={{ marginLeft: 'auto', transform: showMobileLangSubmenu ? 'rotate(180deg)' : 'none' }} />
                </button>

                {showMobileLangSubmenu && (
                  <div style={styles.langSubmenuBox}>
                    {languagesList.map((l) => (
                      <button
                        key={l.name}
                        type="button"
                        onClick={() => handleSelectLang(l.name)}
                        style={{
                          ...styles.langOptionBtn,
                          background: lang === l.name ? '#EFF6FF' : 'none',
                          color: lang === l.name ? '#2563EB' : '#374151',
                          fontWeight: lang === l.name ? 700 : 500,
                        }}
                      >
                        <span>{l.label}</span>
                        {lang === l.name && <Check size={14} color="#2563EB" />}
                      </button>
                    ))}
                  </div>
                )}

                <div style={{ display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '8px' }}>
                  <Link
                    to="/login"
                    onClick={() => setIsMobileMenuOpen(false)}
                    className="btn-secondary"
                    style={{ textAlign: 'center', minHeight: '44px', display: 'inline-flex', alignItems: 'center', justifyContent: 'center', textDecoration: 'none' }}
                  >
                    {t('sign_in')}
                  </Link>
                  <Link
                    to="/register"
                    onClick={() => setIsMobileMenuOpen(false)}
                    className="btn-primary"
                    style={{ textAlign: 'center', minHeight: '44px', display: 'inline-flex', alignItems: 'center', justifyContent: 'center', textDecoration: 'none' }}
                  >
                    Get Started
                  </Link>
                </div>
              </>
            )}
          </div>
        </aside>
      </>
    )}
    </>
  );
};

const styles: { [key: string]: React.CSSProperties } = {
  nav: {
    position: 'sticky',
    top: 0,
    zIndex: 100,
    background: '#FFFFFF',
    borderBottom: '1px solid #E5E7EB',
    boxShadow: '0 2px 4px 0 rgba(0, 0, 0, 0.04)',
    height: '80px',
  },
  container: {
    maxWidth: '1440px',
    margin: '0 auto',
    padding: '0 32px',
    height: '100%',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
  },
  logoContainer: {
    display: 'flex',
    alignItems: 'center',
    gap: '12px',
    textDecoration: 'none',
  },
  logoBadge: {
    width: '36px',
    height: '36px',
    borderRadius: '10px',
    background: '#2563EB',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    boxShadow: '0 2px 4px rgba(37, 99, 235, 0.25)',
  },
  logoText: {
    fontSize: '1.35rem',
    fontWeight: '800',
    color: '#0F172A',
    letterSpacing: '-0.5px',
  },
  navLinks: {
    display: 'flex',
    alignItems: 'center',
    gap: '20px',
    height: '100%',
  },
  link: {
    color: '#4B5563',
    textDecoration: 'none',
    fontWeight: 500,
    fontSize: '0.92rem',
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    height: '100%',
    padding: '0 4px',
    transition: 'all 0.2s ease-in-out',
  },
  loginLink: {
    color: '#374151',
    textDecoration: 'none',
    fontWeight: 600,
    fontSize: '0.92rem',
    padding: '10px 16px',
    borderRadius: '8px',
    transition: 'background 0.2s',
  },
  getStartedBtn: {
    padding: '10px 20px',
    fontSize: '0.92rem',
    fontWeight: 600,
    textDecoration: 'none',
    height: '44px',
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  userSection: {
    display: 'flex',
    alignItems: 'center',
    gap: '12px',
    borderLeft: '1px solid #E5E7EB',
    paddingLeft: '16px',
  },
  profileBadgeBtn: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    background: '#F8FAFC',
    padding: '8px 12px',
    borderRadius: '10px',
    fontSize: '0.85rem',
    border: '1px solid #E5E7EB',
    cursor: 'pointer',
    outline: 'none',
  },
  profileName: {
    maxWidth: '100px',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    color: '#111827',
    fontWeight: 600,
  },
  logoutBtn: {
    background: 'none',
    border: 'none',
    color: '#6B7280',
    cursor: 'pointer',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '6px',
    borderRadius: '6px',
    transition: 'color 0.2s',
  },
  authButtons: {
    display: 'flex',
    alignItems: 'center',
    gap: '12px',
  },
  guestLangBtn: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    background: '#F8FAFC',
    border: '1px solid #E5E7EB',
    padding: '8px 12px',
    borderRadius: '8px',
    fontSize: '0.82rem',
    fontWeight: 600,
    color: '#374151',
    cursor: 'pointer',
  },
  dateTimeBadge: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    background: '#F8FAFC',
    border: '1px solid #E5E7EB',
    padding: '6px 12px',
    borderRadius: '20px',
    fontSize: '0.8rem',
    fontWeight: '500',
    color: '#4B5563',
  },
  dropdownMenu: {
    position: 'absolute',
    top: 'calc(100% + 8px)',
    right: 0,
    width: '220px',
    background: '#FFFFFF',
    border: '1px solid #E5E7EB',
    borderRadius: '12px',
    boxShadow: '0 10px 25px -5px rgba(0, 0, 0, 0.1)',
    zIndex: 1000,
    padding: '8px 0',
    textAlign: 'left',
  },
  menuHeader: {
    padding: '10px 16px',
    display: 'flex',
    flexDirection: 'column',
  },
  menuDivider: {
    height: '1px',
    background: '#E5E7EB',
    margin: '6px 0',
  },
  menuItem: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    padding: '10px 16px',
    fontSize: '0.88rem',
    color: '#374151',
    textDecoration: 'none',
    fontWeight: 500,
    cursor: 'pointer',
    border: 'none',
    background: 'none',
    width: '100%',
    textAlign: 'left',
  },
  langSubmenuBox: {
    background: '#F8FAFC',
    padding: '4px',
    margin: '4px 8px',
    borderRadius: '8px',
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
  },
  langOptionBtn: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '8px 12px',
    borderRadius: '6px',
    border: 'none',
    fontSize: '0.82rem',
    cursor: 'pointer',
    width: '100%',
    textAlign: 'left',
  },
};
