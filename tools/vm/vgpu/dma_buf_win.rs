// SPDX-License-Identifier: GPL-2.0-or-later
//! Minimal Windows (`#[cfg(not(unix))]`) replacement for Linux dma-buf helpers in `metal2vulkan-runtime`.

use super::error::Error;
use super::host_memory::{not_importable, Importer};
use super::image_plan::{ImageFacts, ImagePlan};
use super::memory::Placement;
use super::Device;
use ash::vk;
use metal2vulkan::vk::{Format, FormatFeatureFlags2};
use std::convert::Infallible;
use std::ops::Range;

#[derive(Clone, Copy)]
pub struct DmaBufSource(Infallible);

#[derive(Clone, Copy)]
pub struct DmaBufRunsSource(Infallible);

pub(super) const DRM_FORMAT_MOD_LINEAR: u64 = 0;

pub(super) fn memory_plane_0() -> vk::ImageSubresource {
    vk::ImageSubresource {
        aspect_mask: vk::ImageAspectFlags::MEMORY_PLANE_0_EXT,
        mip_level: 0,
        array_layer: 0,
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum DmaBufRefusal {
    Image,
    Pitch,
    Pages,
    Source,
    Import,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum ModifierMemory {
    DmaBuf,
    Host,
    Own,
    Exported(vk::ExternalMemoryHandleTypeFlags),
}

impl std::fmt::Debug for ModifierMemory {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            ModifierMemory::DmaBuf => f.write_str("DmaBuf"),
            ModifierMemory::Host => f.write_str("Host"),
            ModifierMemory::Own => f.write_str("Own"),
            ModifierMemory::Exported(handle) => write!(f, "Exported({:#x})", handle.as_raw()),
        }
    }
}

impl ModifierMemory {
    pub(super) fn handle_type(self) -> Option<vk::ExternalMemoryHandleTypeFlags> {
        match self {
            ModifierMemory::DmaBuf => Some(vk::ExternalMemoryHandleTypeFlags::DMA_BUF_EXT),
            ModifierMemory::Host => Some(vk::ExternalMemoryHandleTypeFlags::HOST_ALLOCATION_EXT),
            ModifierMemory::Own => None,
            ModifierMemory::Exported(handle) => Some(handle),
        }
    }

    pub(super) fn words(self) -> &'static str {
        match self {
            ModifierMemory::DmaBuf => "dma-bufs",
            ModifierMemory::Host => "host allocations",
            ModifierMemory::Own => "the runtime's own memory",
            ModifierMemory::Exported(vk::ExternalMemoryHandleTypeFlags::DMA_BUF_EXT) => {
                "the runtime's memory exported as dma-bufs"
            }
            ModifierMemory::Exported(_) => {
                "the runtime's memory exported as opaque file descriptors"
            }
        }
    }

    pub(super) fn needs(self) -> vk::ExternalMemoryFeatureFlags {
        match self {
            ModifierMemory::Exported(_) => vk::ExternalMemoryFeatureFlags::EXPORTABLE,
            ModifierMemory::DmaBuf | ModifierMemory::Host | ModifierMemory::Own => {
                vk::ExternalMemoryFeatureFlags::IMPORTABLE
            }
        }
    }
}

impl Device {
    pub(super) fn foreign_acquirer(&self) -> u32 {
        match &self.shared().queue_families[..] {
            [family] => *family,
            _ => vk::QUEUE_FAMILY_IGNORED,
        }
    }

    pub(super) fn dma_buf_unmade(
        &self,
        _plan: &ImagePlan,
        _facts: &ImageFacts<'_>,
    ) -> Result<Result<(u64, Vec<vk::Format>), (DmaBufRefusal, String)>, Error> {
        Ok(Err((DmaBufRefusal::Image, "unsupported on Windows".into())))
    }
    pub(super) unsafe fn ram_span_as_dma_buf(
        &self,
        _importer: &Importer,
        _span: Range<u64>,
        _source: &DmaBufSource,
        _sole: bool,
    ) -> Result<(vk::Buffer, Placement), Error> {
        Err(not_importable())
    }

    pub(super) unsafe fn ram_takes_dma_bufs(
        &self,
        _importer: &Importer,
        _page: Range<u64>,
        _source: &DmaBufSource,
    ) -> bool {
        false
    }

    pub(super) unsafe fn ram_runs_as_dma_buf(
        &self,
        _importer: &Importer,
        _runs: &[Range<u64>],
        _source: &DmaBufRunsSource,
    ) -> Result<(vk::Buffer, Placement), Error> {
        Err(not_importable())
    }

    pub(super) fn modifier_features(&self, _format: Format) -> FormatFeatureFlags2 {
        FormatFeatureFlags2::empty()
    }

    pub(super) fn makes_modifier_images(&self) -> bool {
        false
    }

    pub(super) fn explicit_plane_rows(&self, _plan: &ImagePlan) -> Option<String> {
        Some("unsupported on Windows".into())
    }

    pub(super) fn explicit_plane_pitch(&self, _row_pitch: u64) -> Option<String> {
        Some("unsupported on Windows".into())
    }

    pub(super) fn modifier_image_checks(
        &self,
        _plan: &ImagePlan,
        _facts: &ImageFacts<'_>,
        _memory: ModifierMemory,
    ) -> Result<Result<Vec<vk::Format>, String>, Error> {
        Ok(Err("unsupported on Windows".into()))
    }

    pub(super) fn drm_linear_image(
        &self,
        _plan: &ImagePlan,
        _view_formats: &[vk::Format],
        _modifier: &mut impl vk::ExtendsImageCreateInfo,
        _memory: ModifierMemory,
    ) -> Result<Result<vk::Image, vk::Result>, Error> {
        Ok(Err(vk::Result::ERROR_FEATURE_NOT_PRESENT))
    }
}
