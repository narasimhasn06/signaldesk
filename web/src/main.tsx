import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter, RouterProvider } from 'react-router'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { AuthProvider } from './lib/auth'
import AppLayout from './components/AppLayout'
import LoginPage from './pages/LoginPage'
import TodayPage from './pages/TodayPage'
import MetricsPage from './pages/MetricsPage'
import ActivityPage from './pages/ActivityPage'
import SettingsPage from './pages/SettingsPage'
import NewsPage from './pages/NewsPage'
import TopicsPage from './pages/TopicsPage'
import StudioPage from './pages/StudioPage'
import UploadsPage from './pages/UploadsPage'
import CalendarPage from './pages/CalendarPage'
import PageError from './pages/PageError'
import EchoPage from './pages/EchoPage'
import { PrivacyPage, TermsPage } from './pages/LegalPages'
import './index.css'

const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  // Day 9: public, no sign-in (Google's audit and sign-in screen link here).
  { path: '/privacy', element: <PrivacyPage /> },
  { path: '/terms', element: <TermsPage /> },
  {
    element: <AppLayout />,
    // One page that breaks must not take the menu away.
    children: [{
      errorElement: <PageError />,
      children: [
        { path: '/', element: <TodayPage /> },
        { path: '/news', element: <NewsPage /> },
        { path: '/topics', element: <TopicsPage /> },
        { path: '/studio', element: <StudioPage /> },
        { path: '/uploads', element: <UploadsPage /> },
        { path: '/calendar', element: <CalendarPage /> },
        { path: '/echo', element: <EchoPage /> },
        { path: '/metrics', element: <MetricsPage /> },
        { path: '/activity', element: <ActivityPage /> },
        { path: '/settings', element: <SettingsPage /> },
      ],
    }],
  },
])

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, staleTime: 30_000 } } })

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <RouterProvider router={router} />
      </AuthProvider>
    </QueryClientProvider>
  </StrictMode>,
)
