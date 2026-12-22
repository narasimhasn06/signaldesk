import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter, RouterProvider } from 'react-router'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { AuthProvider } from './lib/auth'
import AppLayout from './components/AppLayout'
import LoginPage from './pages/LoginPage'
import TodayPage from './pages/TodayPage'
import ComingSoonPage from './pages/ComingSoonPage'
import SettingsPage from './pages/SettingsPage'
import NewsPage from './pages/NewsPage'
import TopicsPage from './pages/TopicsPage'
import StudioPage from './pages/StudioPage'
import './index.css'

const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  {
    element: <AppLayout />,
    children: [
      { path: '/', element: <TodayPage /> },
      { path: '/news', element: <NewsPage /> },
      { path: '/topics', element: <TopicsPage /> },
      { path: '/studio', element: <StudioPage /> },
      { path: '/calendar', element: <ComingSoonPage title="Calendar" day={10} /> },
      { path: '/echo', element: <ComingSoonPage title="Echo" day={11} /> },
      { path: '/metrics', element: <ComingSoonPage title="Metrics" day={12} /> },
      { path: '/settings', element: <SettingsPage /> },
    ],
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
