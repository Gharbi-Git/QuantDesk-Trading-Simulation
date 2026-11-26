
import { createContext } from 'react'

import type {
  ResearchTheme,
} from '../../types/preferences'

export const ResearchThemeContext =
  createContext<ResearchTheme>('graphite')
