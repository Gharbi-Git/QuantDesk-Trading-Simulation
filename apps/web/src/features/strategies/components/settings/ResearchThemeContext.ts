
import { createContext } from 'react'

import {
  defaultResearchPreferences,
} from '../../types/preferences'

import type {
  ResearchPreferences,
} from '../../types/preferences'

export const ResearchThemeContext =
  createContext<ResearchPreferences>(
    defaultResearchPreferences(),
  )
