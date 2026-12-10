import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './styles/design-tokens.css'
import './styles/base.css'
import App from './App.tsx'

const root = document.getElementById('root')
if (!root) {
  throw new Error('index.html is missing the #root element')
}

// StrictMode runs extra development-only checks (double rendering, deprecated API warnings). It has no effect in production builds.
createRoot(root).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
